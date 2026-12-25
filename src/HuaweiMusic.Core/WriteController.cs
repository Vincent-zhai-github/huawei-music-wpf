namespace HuaweiMusic.Core;

public sealed record PendingCreateIntent(string? Name, IReadOnlyList<string>? Baseline, string? Id = null);

public interface IWriteIntentStore
{
    Task<PendingCreateIntent?> LoadAsync();

    Task SaveAsync(PendingCreateIntent? intent);
}

public interface IWriteApi
{
    Task<PlaylistList> PlaylistsAsync();

    Task<bool> FavoriteExistAsync(string id);

    Task SetFavoriteAsync(string id, bool favorite);

    Task<string?> CreatePlaylistAsync(string name, IReadOnlyList<string> trackIds);

    Task<PlaylistDetail> PlaylistDetailAsync(string id);

    Task UpdateDescriptionAsync(string id, string description);

    Task DeletePlaylistAsync(string id);
}

public sealed class WriteController
{
    private readonly IWriteApi _api;

    private readonly IWriteIntentStore _intentStore;

    private readonly object _busyLock = new();

    private readonly Dictionary<string, bool> _favoritePending = new(StringComparer.Ordinal);

    private bool _busy;

    private bool _loadedIntent;

    private PendingCreateIntent? _pendingCreate;

    public WriteController(IWriteApi api, IWriteIntentStore? intentStore = null)
    {
        _api = api;
        _intentStore = intentStore ?? NullIntentStore.Instance;
    }

    public bool Busy
    {
        get
        {
            lock (_busyLock)
            {
                return _busy;
            }
        }
    }

    public Task<bool> SetFavorite(string id, bool target)
    {
        return ExclusiveAsync(async () =>
        {
            bool before;
            try
            {
                before = await _api.FavoriteExistAsync(id);
            }
            catch
            {
                throw Uncertain("收藏");
            }

            if (_favoritePending.TryGetValue(id, out var previousTarget))
            {
                if (before != previousTarget)
                {
                    throw Uncertain("上一项收藏操作");
                }

                _favoritePending.Remove(id);
            }

            if (before == target)
            {
                return before;
            }

            _favoritePending[id] = target;
            try
            {
                await _api.SetFavoriteAsync(id, target);
            }
            catch
            {
            }

            bool after;
            try
            {
                after = await _api.FavoriteExistAsync(id);
            }
            catch
            {
                throw Uncertain("收藏");
            }

            if (after != target)
            {
                throw Uncertain("收藏");
            }

            _favoritePending.Remove(id);
            return after;
        });
    }

    public Task<string> CreatePlaylist(string name, IReadOnlyList<string> trackIds)
    {
        return ExclusiveAsync(async () =>
        {
            if (!_loadedIntent)
            {
                var stored = await _intentStore.LoadAsync();
                if (stored != null)
                {
                    if (stored.Name == null || stored.Baseline == null)
                    {
                        throw Uncertain("上一项创建歌单操作");
                    }

                    _pendingCreate = stored;
                }

                _loadedIntent = true;
            }

            if (_pendingCreate != null)
            {
                var pendingBaseline = _pendingCreate.Baseline!;
                var listing = await _api.PlaylistsAsync();
                var candidates = listing.Playlists.Where(item => item.Kind == PlaylistKind.Owned
                    && !pendingBaseline.Contains(item.Id)
                    && item.Title == _pendingCreate.Name
                    && (_pendingCreate.Id == null || item.Id == _pendingCreate.Id)).ToList();
                if (candidates.Count == 1 && (!listing.Truncated || _pendingCreate.Id != null))
                {
                    var found = candidates[0];
                    await _intentStore.SaveAsync(null);
                    _pendingCreate = null;
                    return found.Id;
                }

                throw Uncertain("上一项创建歌单操作");
            }

            var fresh = await _api.PlaylistsAsync();
            if (fresh.Truncated)
            {
                throw new WriteOutcomeException("歌单列表尚未完整读取，无法建立创建基线。");
            }

            var baseline = fresh.Playlists.Select(item => item.Id).ToList();
            _pendingCreate = new PendingCreateIntent(name, baseline);
            await _intentStore.SaveAsync(_pendingCreate);
            string? created = null;
            try
            {
                created = await _api.CreatePlaylistAsync(name, trackIds);
            }
            catch
            {
            }

            if (created != null)
            {
                _pendingCreate = _pendingCreate! with { Id = created };
                await _intentStore.SaveAsync(_pendingCreate);
            }

            var expected = _pendingCreate!;
            var expectedBaseline = expected.Baseline!;
            PlaylistList after;
            try
            {
                after = await _api.PlaylistsAsync();
            }
            catch
            {
                throw Uncertain("创建歌单");
            }

            var matches = after.Playlists.Where(item => item.Kind == PlaylistKind.Owned
                && expectedBaseline.Contains(item.Id) == false
                && item.Title == name
                && (expected.Id == null || item.Id == expected.Id)).ToList();
            if (matches.Count != 1 || (after.Truncated && expected.Id == null))
            {
                throw Uncertain("创建歌单");
            }

            await _intentStore.SaveAsync(null);
            _pendingCreate = null;
            return matches[0].Id;
        });
    }

    public Task<string> UpdateDescription(string id, string description)
    {
        return ExclusiveAsync(async () =>
        {
            await OwnedAsync(id);
            var before = await _api.PlaylistDetailAsync(id);
            if ((before.Playlist.Description ?? "") == description)
            {
                return id;
            }

            try
            {
                await _api.UpdateDescriptionAsync(id, description);
            }
            catch
            {
            }

            PlaylistDetail after;
            try
            {
                after = await _api.PlaylistDetailAsync(id);
            }
            catch
            {
                throw Uncertain("简介修改");
            }

            if ((after.Playlist.Description ?? "") != description)
            {
                throw Uncertain("简介修改");
            }

            return id;
        });
    }

    public Task<string> DeletePlaylist(string id)
    {
        return ExclusiveAsync(async () =>
        {
            await OwnedAsync(id);
            try
            {
                await _api.DeletePlaylistAsync(id);
            }
            catch
            {
            }

            PlaylistList after;
            try
            {
                after = await _api.PlaylistsAsync();
            }
            catch
            {
                throw Uncertain("删除歌单");
            }

            if (after.Truncated || after.Playlists.Any(item => item.Id == id))
            {
                throw Uncertain("删除歌单");
            }

            return id;
        });
    }

    private async Task<PlaylistList> OwnedAsync(string id)
    {
        var listing = await _api.PlaylistsAsync();
        if (!listing.Playlists.Any(item => item.Id == id && item.Kind == PlaylistKind.Owned))
        {
            throw new WriteOutcomeException("只能修改当前账号中已确认的自建歌单。", WriteErrorKind.Permission);
        }

        return listing;
    }

    private async Task<T> ExclusiveAsync<T>(Func<Task<T>> action)
    {
        lock (_busyLock)
        {
            if (_busy)
            {
                throw new WriteOutcomeException("另一项账号写操作正在进行，请稍后再试。");
            }

            _busy = true;
        }

        try
        {
            return await action();
        }
        finally
        {
            lock (_busyLock)
            {
                _busy = false;
            }
        }
    }

    private static WriteOutcomeException Uncertain(string message)
    {
        return new WriteOutcomeException($"{message}结果待确认；请刷新核对，不要重复提交。");
    }

    private sealed class NullIntentStore : IWriteIntentStore
    {
        public static readonly NullIntentStore Instance = new();

        public Task<PendingCreateIntent?> LoadAsync()
        {
            return Task.FromResult<PendingCreateIntent?>(null);
        }

        public Task SaveAsync(PendingCreateIntent? intent)
        {
            return Task.CompletedTask;
        }
    }
}
