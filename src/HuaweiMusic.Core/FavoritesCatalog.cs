namespace HuaweiMusic.Core;

public sealed record FavoritesPageRaw<TTrack>(
    IReadOnlyList<TTrack> Tracks,
    IReadOnlyList<string>? EntryIds,
    int NextStart,
    bool HasMore);

public sealed record FavoritesPage<TTrack>(
    IReadOnlyList<TTrack> Tracks,
    int NextStart,
    bool HasMore,
    long? Total,
    bool Truncated = false);

public sealed record FavoritesSummary(long Total, bool Truncated);

public sealed class FavoritesCatalog<TTrack>
{
    public const int ServerLimit = 1500;

    public delegate Task<FavoritesPageRaw<TTrack>> ReadFavoritesPage(int start, int limit);

    private readonly record struct PageResult(FavoritesPageRaw<TTrack> Raw, long? Total, bool Truncated);

    private readonly ReadFavoritesPage _readPage;
    private readonly Func<TTrack, string> _idOf;
    private readonly int _limit;
    private readonly int _maxPages;
    private readonly object _sync = new();
    private readonly Dictionary<string, FavoritesPageRaw<TTrack>> _pages = new();
    private readonly Dictionary<string, Task<PageResult>> _pending = new();
    private long _version;
    private long? _total;
    private bool _truncated;
    private Task<FavoritesSummary>? _counting;

    public FavoritesCatalog(ReadFavoritesPage readPage, Func<TTrack, string> idOf, int limit = 50, int maxPages = 2000)
    {
        _readPage = readPage;
        _idOf = idOf;
        _limit = limit;
        _maxPages = maxPages;
    }

    public void Invalidate()
    {
        lock (_sync)
        {
            _version++;
            _total = null;
            _truncated = false;
            _counting = null;
            _pages.Clear();
            _pending.Clear();
        }
    }

    public Task<FavoritesPage<TTrack>> PageAsync(int start = 0, int? pageLimit = null)
    {
        return AwaitViewAsync(PageCoreAsync(start, pageLimit ?? _limit));
    }

    public Task<FavoritesSummary> SummaryAsync()
    {
        lock (_sync)
        {
            if (_total is long total)
            {
                return Task.FromResult(new FavoritesSummary(total, _truncated));
            }

            if (_counting != null)
            {
                return _counting;
            }

            var current = _version;
            var scan = ScanAsync(current);
            _counting = scan;
            _ = FinalizeCountingAsync(scan);
            return scan;
        }
    }

    private Task<PageResult> PageCoreAsync(int start, int limit)
    {
        Task<PageResult> request;
        string key;
        lock (_sync)
        {
            key = $"{start}:{limit}";
            if (_pages.TryGetValue(key, out var cached))
            {
                return Task.FromResult(new PageResult(cached, _total, _truncated));
            }

            if (_pending.TryGetValue(key, out var inflight))
            {
                return inflight;
            }

            var current = _version;
            request = RequestPageAsync(key, start, limit, current);
            _pending[key] = request;
        }

        return AwaitAndReleaseAsync(key, request);
    }

    private async Task<PageResult> AwaitAndReleaseAsync(string key, Task<PageResult> request)
    {
        try
        {
            return await request.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                if (_pending.TryGetValue(key, out var currentRequest) && ReferenceEquals(currentRequest, request))
                {
                    _pending.Remove(key);
                }
            }
        }
    }

    private async Task<PageResult> RequestPageAsync(string key, int start, int limit, long current)
    {
        var raw = await _readPage(start, limit).ConfigureAwait(false);
        lock (_sync)
        {
            if (current != _version)
            {
                throw Stale();
            }

            _pages[key] = raw;
            if (start == 0 && !raw.HasMore)
            {
                var count = new HashSet<string>(raw.EntryIds ?? raw.Tracks.Select(_idOf)).Count;
                _total = count;
                _truncated = count >= ServerLimit;
            }

            return new PageResult(raw, _total, _truncated);
        }
    }

    private async Task<FavoritesSummary> ScanAsync(long current)
    {
        var ids = new HashSet<string>();
        var start = 0;
        for (var number = 0; number < _maxPages; number++)
        {
            var result = await PageCoreAsync(start, _limit).ConfigureAwait(false);
            lock (_sync)
            {
                if (current != _version)
                {
                    throw Stale();
                }
            }

            var before = ids.Count;
            foreach (var id in result.Raw.EntryIds ?? result.Raw.Tracks.Select(_idOf))
            {
                ids.Add(id);
            }

            if (!result.Raw.HasMore)
            {
                var truncated = ids.Count >= ServerLimit;
                lock (_sync)
                {
                    _total = ids.Count;
                    _truncated = truncated;
                }

                return new FavoritesSummary(ids.Count, truncated);
            }

            if (ids.Count == before || result.Raw.NextStart <= start)
            {
                throw new InvalidOperationException("收藏分页没有进展，尚不能确认总数。请刷新重试。");
            }

            start = result.Raw.NextStart;
        }

        throw new InvalidOperationException("收藏分页达到安全上限，尚不能确认总数。");
    }

    private async Task FinalizeCountingAsync(Task<FavoritesSummary> scan)
    {
        try
        {
            await scan.ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_counting, scan))
                {
                    _counting = null;
                }
            }
        }
    }

    private static async Task<FavoritesPage<TTrack>> AwaitViewAsync(Task<PageResult> request)
    {
        return ToView(await request.ConfigureAwait(false));
    }

    private static FavoritesPage<TTrack> ToView(PageResult result)
    {
        return new FavoritesPage<TTrack>(
            result.Raw.Tracks, result.Raw.NextStart, result.Raw.HasMore, result.Total, result.Truncated);
    }

    private static InvalidOperationException Stale()
    {
        return new InvalidOperationException("收藏列表已刷新，请重新读取。");
    }
}
