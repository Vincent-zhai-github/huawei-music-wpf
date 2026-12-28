using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public enum AppViewKind
{
    Hall,
    ListenNow,
    DailyRecommend,
    Favorites,
    Playlists,
    Playlist,
    Search,
    History,
    Downloads,
    Album,
    Artist,
    Settings,
}

public sealed record AppView(
    AppViewKind Kind,
    Playlist? Playlist = null,
    string? AlbumId = null,
    string? ArtistId = null,
    string? Query = null);

public enum LyricsStatus
{
    Idle,
    Loading,
    Ready,
    Empty,
    Error,
}

public sealed record LyricsViewState(
    string? TrackId,
    LyricsStatus Status,
    LyricsDoc? Doc,
    double OffsetSeconds,
    string? ErrorMessage = null,
    bool LocalSource = false);

public sealed class AppContext
{
    private readonly object _sync = new();
    private readonly HashSet<string> _favoriteIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _knownFavoriteIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _favoritePending = new(StringComparer.Ordinal);
    private IReadOnlyList<Track> _localHistory = Array.Empty<Track>();
    private IReadOnlyList<Track>? _recentTracks;
    private IReadOnlyList<Track>? _favoritePreview;
    private Task<IReadOnlyList<Track>>? _recentTask;
    private Task<IReadOnlyList<Track>>? _favoritePreviewTask;
    private long _favoriteRevision;
    private long _accountEpoch;
    private int _busyCount;
    private readonly List<AppView> _history = new();
    private bool _returning;

    public event Action<string>? NoticePosted;

    public event Action<AppView>? ViewChanged;

    public event Action? FavoriteChanged;

    public event Action<IReadOnlyList<Track>>? LocalHistoryChanged;

    public event Action? BusyChanged;

    public event Action? LibraryOverviewChanged;

    public event Action<LyricsViewState>? LyricsChanged;

    public bool Busy => _busyCount > 0;

    private LyricsViewState _lyrics = new(null, LyricsStatus.Idle, null, 0);
    private int _lyricsRequestId;
    private LyricPreferences _preferences = PreferencesStore.Defaults;
    private bool _preferencesLoaded;

    public LyricsViewState Lyrics => _lyrics;

    public async Task EnsureLyricsAsync(Track track)
    {
        var requestId = Interlocked.Increment(ref _lyricsRequestId);
        var offset = await ReadLyricOffsetAsync(track.Id).ConfigureAwait(true);
        SetLyrics(new LyricsViewState(track.Id, LyricsStatus.Loading, null, offset));
        var result = await Music.GetLyricsAsync(
            new LyricsInput(
                track.Id,
                track.Title,
                track.Artists.Count > 0 ? track.Artists[0].Name : null,
                track.Album?.Title,
                track.DurationSeconds),
            thirdParty: Settings.Current.ThirdPartyLyrics).ConfigureAwait(true);
        if (requestId != Volatile.Read(ref _lyricsRequestId))
        {
            return;
        }

        if (!result.Ok)
        {
            SetLyrics(_lyrics with { Status = LyricsStatus.Error, ErrorMessage = result.Error!.Message });
            return;
        }

        var doc = result.Value;
        SetLyrics(_lyrics with
        {
            Status = doc is { Lines.Count: > 0 } ? LyricsStatus.Ready : LyricsStatus.Empty,
            Doc = doc,
            LocalSource = doc?.Source == "local",
            ErrorMessage = null,
        });
    }

    public async Task ChangeLyricOffsetAsync(Track track, double offset)
    {
        var clean = PreferencesStore.CleanOffset(offset);
        var prefs = await EnsurePreferencesAsync().ConfigureAwait(true);
        var trackOffsets = new Dictionary<string, double>(prefs.TrackOffsets, StringComparer.Ordinal)
        {
            [track.Id] = clean,
        };
        _preferences = prefs with { Offset = clean, TrackOffsets = trackOffsets };
        await PreferencesStore.SaveAsync(AppServices.DataDirectory, _preferences).ConfigureAwait(true);
        SetLyrics(_lyrics with { OffsetSeconds = clean });
    }

    public async Task<LyricsDoc> ImportLocalLyricAsync(Track track, string filePath)
    {
        var (text, fileName) = await Music.LyricFiles.ReadLyricsFileAsync(filePath).ConfigureAwait(true);
        var doc = LyricsParser.Parse(text);
        await Music.LyricFiles.WriteLocalAsync(track.Id, fileName, doc).ConfigureAwait(true);
        Music.ForgetLyrics(track.Id);
        await EnsureLyricsAsync(track).ConfigureAwait(true);
        return doc;
    }

    public async Task<bool> RemoveLocalLyricAsync(Track track)
    {
        var removed = await Music.LyricFiles.RemoveLocalAsync(track.Id).ConfigureAwait(true);
        Music.ForgetLyrics(track.Id);
        await EnsureLyricsAsync(track).ConfigureAwait(true);
        return removed;
    }

    private async Task<double> ReadLyricOffsetAsync(string trackId)
    {
        var prefs = await EnsurePreferencesAsync().ConfigureAwait(true);
        return prefs.TrackOffsets.TryGetValue(trackId, out var own) && own != 0 ? own : prefs.Offset;
    }

    private async Task<LyricPreferences> EnsurePreferencesAsync()
    {
        if (!_preferencesLoaded)
        {
            _preferences = await PreferencesStore.LoadAsync(AppServices.DataDirectory).ConfigureAwait(true);
            _preferencesLoaded = true;
        }

        return _preferences;
    }

    private void SetLyrics(LyricsViewState state)
    {
        _lyrics = state;
        LyricsChanged?.Invoke(state);
    }

    public void SetBusy(bool value)
    {
        var next = Math.Max(0, _busyCount + (value ? 1 : -1));
        if (next == _busyCount)
        {
            return;
        }

        _busyCount = next;
        BusyChanged?.Invoke();
    }

    public AppView View { get; private set; } = new(AppViewKind.Hall);

    public AuthService Auth => AppServices.Auth;

    public MusicService Music => AppServices.Music;

    public PlaybackService Playback => AppServices.Playback;

    public DownloadService Download => AppServices.Download;

    public LocalHistoryStore HistoryStore => AppServices.LocalHistory;

    public AppSettingsController Settings => AppServices.Settings;

    public UpdateService Updates => AppServices.Updates;

    public IReadOnlyList<Track> LocalHistory => _localHistory;

    public long FavoriteRevision => Interlocked.Read(ref _favoriteRevision);

    public void Notice(string message)
    {
        NoticePosted?.Invoke(message);
    }

    public void RequestDownload(Track track)
    {
        var result = Download.Enqueue(track);
        Notice(result switch
        {
            DownloadEnqueueResult.Enqueued => $"已加入下载队列：{track.Title}",
            DownloadEnqueueResult.AlreadyActive => $"已在下载队列中：{track.Title}",
            DownloadEnqueueResult.AlreadyCompleted => $"已下载过：{track.Title}（下载浮层可查看）",
            _ => $"无法下载（无版权）：{track.Title}",
        });
    }

    public void RequestDownloadMany(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 1)
        {
            RequestDownload(tracks[0]);
            return;
        }

        var result = Download.EnqueueMany(tracks);
        var parts = new List<string>(4);
        if (result.Enqueued > 0)
        {
            parts.Add($"已加入队列 {result.Enqueued} 首");
        }

        if (result.AlreadyActive > 0)
        {
            parts.Add($"{result.AlreadyActive} 首已在下载队列");
        }

        if (result.AlreadyCompleted > 0)
        {
            parts.Add($"{result.AlreadyCompleted} 首已下载过");
        }

        if (result.Unavailable > 0)
        {
            parts.Add($"{result.Unavailable} 首无版权跳过");
        }

        Notice(parts.Count > 0 ? string.Join("，", parts) + "。" : "没有可下载的歌曲。");
    }

    public bool CanGoBack => _history.Count > 0;

    public void Navigate(AppView view)
    {
        if (!_returning && !SameView(View, view))
        {
            _history.Add(View);
            if (_history.Count > 50)
            {
                _history.RemoveAt(0);
            }
        }

        View = view;
        ViewChanged?.Invoke(view);
    }

    public void NavigateBack()
    {
        if (_history.Count == 0)
        {
            return;
        }

        var target = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        _returning = true;
        try
        {
            Navigate(target);
        }
        finally
        {
            _returning = false;
        }
    }

    public void ClearNavigation()
    {
        _history.Clear();
        _returning = false;
    }

    private static bool SameView(AppView left, AppView right)
    {
        return left.Kind == right.Kind
            && left.Playlist?.Id == right.Playlist?.Id
            && left.AlbumId == right.AlbumId
            && left.ArtistId == right.ArtistId
            && left.Query == right.Query;
    }

    public bool? FavoriteOf(string trackId)
    {
        lock (_sync)
        {
            return _knownFavoriteIds.Contains(trackId) ? _favoriteIds.Contains(trackId) : null;
        }
    }

    public async Task<bool?> EnsureFavoriteStateAsync(string trackId)
    {
        var known = FavoriteOf(trackId);
        if (known != null)
        {
            return known;
        }

        if (Auth.CurrentSession == null)
        {
            return null;
        }

        var result = await Music.GetFavoriteStateAsync(trackId).ConfigureAwait(true);
        if (!result.Ok)
        {
            return null;
        }

        SetFavoriteState(trackId, result.Value);
        return result.Value;
    }

    public void SetFavoriteState(string trackId, bool favorite)
    {
        lock (_sync)
        {
            _knownFavoriteIds.Add(trackId);
            if (favorite)
            {
                _favoriteIds.Add(trackId);
            }
            else
            {
                _favoriteIds.Remove(trackId);
            }
        }

        RaiseFavoriteChanged();
    }

    public void RaiseFavoriteChanged()
    {
        FavoriteChanged?.Invoke();
    }

    public async Task ToggleFavoriteAsync(Track track, bool favorite)
    {
        lock (_sync)
        {
            if (_favoritePending.Contains(track.Id))
            {
                return;
            }

            _favoritePending.Add(track.Id);
        }

        try
        {
            bool? known;
            lock (_sync)
            {
                known = _knownFavoriteIds.Contains(track.Id) ? _favoriteIds.Contains(track.Id) : null;
            }

            if (known == null)
            {
                var before = await Music.GetFavoriteStateAsync(track.Id).ConfigureAwait(true);
                if (!before.Ok)
                {
                    Notice(before.Error!.Message);
                    return;
                }

                SetFavoriteState(track.Id, before.Value);
                favorite = !before.Value;
            }

            var result = await Music.SetFavoriteAsync(track.Id, favorite).ConfigureAwait(true);
            if (!result.Ok)
            {
                Notice(result.Error!.Message);
                return;
            }

            SetFavoriteState(track.Id, result.Value);
            Interlocked.Increment(ref _favoriteRevision);
            _favoritePreview = null;
            RaiseFavoriteChanged();
            Notice(result.Value ? $"已收藏「{track.Title}」。" : $"已取消收藏「{track.Title}」。");
        }
        finally
        {
            lock (_sync)
            {
                _favoritePending.Remove(track.Id);
            }
        }
    }

    public IReadOnlyList<Track> RecentTracks => _recentTracks ?? _localHistory;

    public async Task<IReadOnlyList<Track>> EnsureRecentTracksAsync(bool refresh = false)
    {
        if (!refresh && _recentTracks != null)
        {
            return _recentTracks;
        }

        if (!refresh && _localHistory.Count > 0)
        {
            _recentTracks = _localHistory;
            return _recentTracks;
        }

        _recentTask ??= LoadRecentTracksAsync();
        try
        {
            return await _recentTask.ConfigureAwait(true);
        }
        finally
        {
            _recentTask = null;
        }
    }

    public async Task<IReadOnlyList<Track>> EnsureFavoritePreviewAsync(int count = 12, bool refresh = false)
    {
        if (!refresh && _favoritePreview != null && _favoritePreview.Count >= count)
        {
            return _favoritePreview;
        }

        _favoritePreviewTask ??= LoadFavoritePreviewAsync(count);
        try
        {
            return await _favoritePreviewTask.ConfigureAwait(true);
        }
        finally
        {
            _favoritePreviewTask = null;
        }
    }

    private async Task<IReadOnlyList<Track>> LoadRecentTracksAsync()
    {
        var epoch = Interlocked.Read(ref _accountEpoch);
        if (_localHistory.Count > 0)
        {
            _recentTracks = _localHistory;
            return _recentTracks;
        }

        if (Auth.CurrentSession == null)
        {
            return Array.Empty<Track>();
        }

        var result = await Music.GetRemoteHistoryAsync().ConfigureAwait(true);
        if (epoch != Interlocked.Read(ref _accountEpoch))
        {
            return Array.Empty<Track>();
        }

        _recentTracks = result.Ok && result.Value != null
            ? result.Value.Tracks
            : Array.Empty<Track>();
        LibraryOverviewChanged?.Invoke();
        return _recentTracks;
    }

    private async Task<IReadOnlyList<Track>> LoadFavoritePreviewAsync(int count)
    {
        var epoch = Interlocked.Read(ref _accountEpoch);
        if (Auth.CurrentSession == null)
        {
            return Array.Empty<Track>();
        }

        var result = await Music.GetFavoritesAsync(0, Math.Max(1, count), false).ConfigureAwait(true);
        if (epoch != Interlocked.Read(ref _accountEpoch))
        {
            return Array.Empty<Track>();
        }

        _favoritePreview = result.Ok && result.Value != null
            ? result.Value.Tracks
            : Array.Empty<Track>();
        foreach (var track in _favoritePreview)
        {
            SetFavoriteState(track.Id, true);
        }

        LibraryOverviewChanged?.Invoke();
        return _favoritePreview;
    }

    public async Task LoadLocalHistoryAsync()
    {
        var entries = await HistoryStore.LoadAsync().ConfigureAwait(true);
        SetLocalHistory(entries);
    }

    public async Task RecordLocalHistoryAsync(Track track)
    {
        var entries = await HistoryStore.RecordAsync(track).ConfigureAwait(true);
        SetLocalHistory(entries);
    }

    public async Task ClearPersonalStateAsync()
    {
        Interlocked.Increment(ref _accountEpoch);
        Interlocked.Increment(ref _lyricsRequestId);
        lock (_sync)
        {
            _favoriteIds.Clear();
            _knownFavoriteIds.Clear();
            _favoritePending.Clear();
        }

        await HistoryStore.ClearAsync().ConfigureAwait(true);
        _recentTracks = null;
        _favoritePreview = null;
        _recentTask = null;
        _favoritePreviewTask = null;
        SetLocalHistory(Array.Empty<Track>());
        SetLyrics(new LyricsViewState(null, LyricsStatus.Idle, null, 0));
        RaiseFavoriteChanged();
    }

    private void SetLocalHistory(IReadOnlyList<Track> entries)
    {
        var followedLocal = ReferenceEquals(_recentTracks, _localHistory);
        _localHistory = entries;
        if (followedLocal || _recentTracks == null)
        {
            _recentTracks = entries.Count > 0 ? entries : null;
        }

        LocalHistoryChanged?.Invoke(entries);
        LibraryOverviewChanged?.Invoke();
    }
}
