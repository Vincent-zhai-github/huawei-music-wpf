using System.Net.Http;
using System.Text.Json;

namespace HuaweiMusic.Core;

public sealed record PlaylistListResult(
    IReadOnlyList<Playlist> Playlists,
    bool Truncated,
    bool Cached,
    DateTimeOffset? CachedAt);

public sealed record PlaylistDetailResult(PlaylistDetail Detail, bool Cached, DateTimeOffset? CachedAt);

public sealed record DailyRecommendResult(DailyRecommendPage Page, bool Cached, DateTimeOffset? CachedAt);

public sealed record LyricsInput(
    string TrackId,
    string? Title = null,
    string? Artist = null,
    string? Album = null,
    double? DurationSeconds = null);

public sealed class MusicService
{
    private const string PlaylistCachePrefix = "playlist";

    private readonly Func<MusicSession?> _sessionProvider;
    private readonly Func<bool> _transitioning;
    private readonly Func<bool> _loginInProgress;
    private readonly Func<long> _epochVersion;
    private readonly Func<long, bool> _isEpochCurrent;
    private readonly Func<Exception, AppError?> _expiredFailure;
    private readonly HttpFetch? _fetch;
    private readonly string _intentDirectory;
    private readonly LibraryCache _memory = new();

    private WriteController? _writer;
    private FavoritesCatalog<Track>? _catalog;
    private readonly object _accountSync = new();

    private LyricsCache? _lyricsCache;
    private readonly object _lyricsSync = new();
    private readonly Dictionary<string, LyricsDoc?> _lyrics = new(StringComparer.Ordinal);

    private static readonly Lazy<HttpClient> ThirdPartyClient = new(() =>
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    });

    public LyricsCache LyricFiles => _lyricsCache ??= new LyricsCache(_intentDirectory);

    public MusicService(
        Func<MusicSession?> sessionProvider,
        Func<bool> transitioning,
        Func<bool> loginInProgress,
        Func<long> epochVersion,
        Func<long, bool> isEpochCurrent,
        Func<Exception, AppError?> expiredFailure,
        string intentDirectory,
        HttpFetch? fetch = null)
    {
        _sessionProvider = sessionProvider;
        _transitioning = transitioning;
        _loginInProgress = loginInProgress;
        _epochVersion = epochVersion;
        _isEpochCurrent = isEpochCurrent;
        _expiredFailure = expiredFailure;
        _intentDirectory = intentDirectory;
        _fetch = fetch;
    }

    public void ResetAccountState()
    {
        lock (_accountSync)
        {
            _writer = null;
            try
            {
                _catalog?.Invalidate();
            }
            catch
            {
            }

            _catalog = null;
            _memory.Clear();
            lock (_lyricsSync)
            {
                _lyrics.Clear();
            }
        }
    }

    public async Task<Result<FavoritesPage<Track>>> GetFavoritesAsync(int start, int limit, bool refresh)
    {
        if (_transitioning())
        {
            return AuthFailure("正在退出登录，请稍后重试。");
        }

        var session = _sessionProvider();
        if (session == null)
        {
            return AuthFailure("请先登录华为音乐。");
        }

        var epoch = _epochVersion();
        try
        {
            var catalog = Catalog(session);
            if (refresh)
            {
                catalog.Invalidate();
            }

            var page = await catalog.PageAsync(start, limit).ConfigureAwait(false);
            if (!_isEpochCurrent(epoch))
            {
                return AuthFailure("账号状态已更改，请重新读取收藏。");
            }

            return Result<FavoritesPage<Track>>.Success(page);
        }
        catch (Exception error)
        {
            return Result<FavoritesPage<Track>>.Failure(
                _expiredFailure(error) ?? AppResult.ErrorFrom(error, "读取收藏失败"));
        }
    }

    public Task<Result<FavoritesSummary>> GetFavoritesSummaryAsync()
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新统计收藏。",
            session => Catalog(session).SummaryAsync());
    }

    public async Task<Result<PlaylistListResult>> GetPlaylistsAsync(bool refresh)
    {
        if (!refresh && _memory.TryGet<PlaylistList>("playlists") is { } hit)
        {
            return Result<PlaylistListResult>.Success(new PlaylistListResult(
                hit.Data.Playlists, hit.Data.Truncated, true, ToOffset(hit.SavedAtTicks)));
        }

        var result = await SessionRequestAsync(
            "账号状态已更改，请刷新。",
            session => HuaweiApi.PlaylistsAsync(session, _fetch)).ConfigureAwait(false);
        if (result.Ok && result.Value != null)
        {
            _memory.Set("playlists", result.Value);
            return Result<PlaylistListResult>.Success(new PlaylistListResult(
                result.Value.Playlists, result.Value.Truncated, false, null));
        }

        return Result<PlaylistListResult>.Failure(result.Error!);
    }

    public async Task<Result<OperationPage>> GetOperationPageAsync(int pageType, bool refresh = false)
    {
        var key = $"operation:{pageType}";
        if (!refresh && _memory.TryGet<OperationPage>(key) is { } hit)
        {
            return Result<OperationPage>.Success(hit.Data);
        }

        try
        {
            var page = await HuaweiApi.OperationPageAsync(pageType, hasRecommend: true, _fetch)
                .ConfigureAwait(false);
            if (page.Columns.Count > 0)
            {
                _memory.Set(key, page);
            }

            return Result<OperationPage>.Success(page);
        }
        catch (Exception error)
        {
            return Result<OperationPage>.Failure(AppResult.ErrorFrom(error, "读取音乐厅运营内容失败"));
        }
    }

    public async Task<Result<PlaylistDetailResult>> GetPlaylistDetailAsync(
        string playlistId, PlaylistKind kind, int start, int limit, bool refresh)
    {
        var key = $"playlist:{kind.ToString().ToLowerInvariant()}:{playlistId}:{start}:{limit}";
        if (!refresh && _memory.TryGet<PlaylistDetail>(key) is { } hit)
        {
            return Result<PlaylistDetailResult>.Success(new PlaylistDetailResult(
                hit.Data, true, ToOffset(hit.SavedAtTicks)));
        }

        var result = await SessionRequestAsync(
            "账号状态已更改，请刷新。",
            session => HuaweiApi.PlaylistDetailAsync(session, playlistId, kind, start, limit, _fetch))
            .ConfigureAwait(false);
        if (result.Ok && result.Value != null)
        {
            _memory.Set(key, result.Value);
            return Result<PlaylistDetailResult>.Success(new PlaylistDetailResult(result.Value, false, null));
        }

        return Result<PlaylistDetailResult>.Failure(result.Error!);
    }

    public Task<Result<SearchPage>> GetSearchAsync(string query, int start, int limit)
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新搜索。",
            session => HuaweiApi.SearchAsync(session, query, start, limit, _fetch));
    }

    public Task<Result<HistoryPage>> GetRemoteHistoryAsync()
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新读取历史。",
            session => HuaweiApi.HistoryAsync(session, _fetch));
    }

    public async Task<Result<DailyRecommendResult>> GetDailyRecommendAsync(
        bool refresh = false, string? clientVersion = null)
    {
        var version = MusicClient.NormalizeDailyRecommendVersion(clientVersion);
        var key = $"daily-recommend:{version}";
        if (!refresh && _memory.TryGet<DailyRecommendPage>(key) is { } hit)
        {
            var cachedAt = ToOffset(hit.SavedAtTicks);
            if (cachedAt.ToLocalTime().Date == DateTime.Today)
            {
                return Result<DailyRecommendResult>.Success(new DailyRecommendResult(hit.Data, true, cachedAt));
            }
        }

        var result = await SessionRequestAsync(
            "账号状态已更改，请重新读取每日推荐。",
            session => HuaweiApi.DailyRecommendAsync(session, version, _fetch)).ConfigureAwait(false);
        if (result.Ok && result.Value != null)
        {
            if (result.Value.Tracks.Count > 0)
            {
                _memory.Set(key, result.Value);
            }

            return Result<DailyRecommendResult>.Success(new DailyRecommendResult(result.Value, false, null));
        }

        return Result<DailyRecommendResult>.Failure(result.Error!);
    }

    public Task<Result<PrivateFmBatch>> GetPrivateFmAsync(
        bool initial = true,
        PrivateFmFeedback? feedback = null)
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新获取现在就听推荐。",
            session => HuaweiApi.PrivateFmAsync(session, initial, feedback, _fetch));
    }

    public Task<Result<AlbumDetail>> GetAlbumAsync(string albumId, int start, int limit)
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新读取专辑。",
            session => HuaweiApi.AlbumAsync(session, albumId, start, limit, _fetch));
    }

    public Task<Result<ArtistDetail>> GetArtistAsync(string artistId)
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新读取歌手。",
            session => HuaweiApi.ArtistAsync(session, artistId, _fetch));
    }

    public async Task<Result<LyricsDoc?>> GetLyricsAsync(LyricsInput input, bool thirdParty = true)
    {
        lock (_lyricsSync)
        {
            if (_lyrics.TryGetValue(input.TrackId, out var hit)
                && (thirdParty || !IsThirdPartySource(hit?.Source)))
            {
                return Result<LyricsDoc?>.Success(hit);
            }
        }

        LyricsCache.LocalLyrics? local = null;
        try
        {
            local = await LyricFiles.ReadLocalAsync(input.TrackId).ConfigureAwait(false);
        }
        catch
        {
        }

        if (local != null)
        {
            RememberLyrics(input.TrackId, local.Doc);
            return Result<LyricsDoc?>.Success(local.Doc);
        }

        LyricsDoc? cached = null;
        try
        {
            cached = await LyricFiles.ReadCachedAsync(input.TrackId).ConfigureAwait(false);
        }
        catch
        {
        }

        if (cached != null && (thirdParty || !IsThirdPartySource(cached.Source)))
        {
            RememberLyrics(input.TrackId, cached);
            return Result<LyricsDoc?>.Success(cached);
        }

        var official = await SessionRequestAsync(
            "账号状态已更改，请重新读取歌词。",
            session => HuaweiLyricsAsync(session, input.TrackId)).ConfigureAwait(false);
        if (!official.Ok)
        {
            return Result<LyricsDoc?>.Failure(official.Error!);
        }

        var doc = official.Value!;
        if (doc.Lines.Count > 0)
        {
            doc = doc with { Source = "huawei" };
            RememberLyrics(input.TrackId, doc);
            try
            {
                await LyricFiles.WriteCachedAsync(input.TrackId, doc).ConfigureAwait(false);
            }
            catch
            {
            }

            return Result<LyricsDoc?>.Success(doc);
        }

        if (thirdParty)
        {
            LyricsDoc? fallback = null;
            try
            {
                fallback = await LyricsFallback.ThirdPartyLyricsAsync(
                    ThirdPartyClient.Value,
                    new LyricsQuery(input.Title, input.Artist, input.Album, input.DurationSeconds))
                    .ConfigureAwait(false);
            }
            catch
            {
            }

            if (fallback != null)
            {
                RememberLyrics(input.TrackId, fallback);
                try
                {
                    await LyricFiles.WriteCachedAsync(input.TrackId, fallback).ConfigureAwait(false);
                }
                catch
                {
                }

                return Result<LyricsDoc?>.Success(fallback);
            }
        }

        return Result<LyricsDoc?>.Success(doc);
    }

    private static bool IsThirdPartySource(string? source)
    {
        return !string.IsNullOrEmpty(source)
            && !string.Equals(source, "huawei", StringComparison.Ordinal)
            && !string.Equals(source, "local", StringComparison.Ordinal);
    }

    public void RememberLyrics(string trackId, LyricsDoc doc)
    {
        lock (_lyricsSync)
        {
            _lyrics[trackId] = doc;
        }
    }

    public void ForgetLyrics(string trackId)
    {
        lock (_lyricsSync)
        {
            _lyrics.Remove(trackId);
        }
    }

    public Task<Result<bool>> GetFavoriteStateAsync(string trackId)
    {
        return SessionRequestAsync(
            "账号状态已更改，请重新读取收藏状态。",
            session => HuaweiApi.FavoriteExistAsync(session, trackId, _fetch));
    }

    public async Task<Result<bool>> SetFavoriteAsync(string trackId, bool favorite)
    {
        var result = await SessionWriteAsync(session =>
            Writer().SetFavorite(trackId, favorite)).ConfigureAwait(false);
        if (result.Ok)
        {
            lock (_accountSync)
            {
                _catalog?.Invalidate();
            }
        }

        return result;
    }

    public async Task<Result<string>> CreatePlaylistAsync(string name, IReadOnlyList<string> trackIds)
    {
        return await PlaylistWriteAsync(session => Writer().CreatePlaylist(name, trackIds)).ConfigureAwait(false);
    }

    public async Task<Result<string>> UpdatePlaylistDescriptionAsync(string playlistId, string description)
    {
        return await PlaylistWriteAsync(session => Writer().UpdateDescription(playlistId, description))
            .ConfigureAwait(false);
    }

    public async Task<Result<string>> DeletePlaylistAsync(string playlistId)
    {
        return await PlaylistWriteAsync(session => Writer().DeletePlaylist(playlistId)).ConfigureAwait(false);
    }

    private async Task<Result<string>> PlaylistWriteAsync(Func<MusicSession, Task<string>> run)
    {
        var result = await SessionWriteAsync(run).ConfigureAwait(false);
        if (result.Ok)
        {
            _memory.InvalidatePrefix(PlaylistCachePrefix);
        }

        return result;
    }

    private async Task<LyricsDoc> HuaweiLyricsAsync(MusicSession session, string trackId)
    {
        var response = await new MusicClient(session, _fetch)
            .ResolvePlayback(trackId, "standard").ConfigureAwait(false);
        var address = LyricResource.LyricAddressFrom(response);
        if (address != null)
        {
            try
            {
                var text = await DownloadLyricTextAsync(address).ConfigureAwait(false);
                if (text != null)
                {
                    var parsed = LyricsParser.Parse(text);
                    if (parsed.Lines.Count > 0)
                    {
                        return parsed;
                    }
                }
            }
            catch
            {
            }
        }

        var inline = LyricResource.InlineLyricsFrom(response);
        return inline != null
            ? LyricsParser.Parse(inline)
            : new LyricsDoc(false, Array.Empty<LyricLine>());
    }

    private async Task<string?> DownloadLyricTextAsync(string address)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("accept", "text/plain,*/*");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await (_fetch ?? HttpTransport.Default)(request, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await LyricResource.ReadBoundedTextAsync(response, LyricResource.MaxBytes).ConfigureAwait(false);
    }

    private async Task<Result<T>> SessionRequestAsync<T>(string staleMessage, Func<MusicSession, Task<T>> run)
    {
        if (_transitioning())
        {
            return AuthFailure<T>("正在退出登录，请稍后重试。");
        }

        var session = _sessionProvider();
        if (session == null)
        {
            return AuthFailure<T>("请先登录华为音乐。");
        }

        var epoch = _epochVersion();
        T data;
        try
        {
            data = await run(session).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return Result<T>.Failure(_expiredFailure(error) ?? AppResult.ErrorFrom(error));
        }

        if (!_isEpochCurrent(epoch))
        {
            return AuthFailure<T>(staleMessage);
        }

        return Result<T>.Success(data);
    }

    private async Task<Result<T>> SessionWriteAsync<T>(Func<MusicSession, Task<T>> run)
    {
        if (_loginInProgress())
        {
            return Result<T>.Failure(
                new AppError(ErrorKind.Unknown, "登录正在进行，请稍后再修改音乐库。", false));
        }

        return await SessionRequestAsync("账号状态已更改，写操作结果未确认。", run).ConfigureAwait(false);
    }

    private FavoritesCatalog<Track> Catalog(MusicSession session)
    {
        lock (_accountSync)
        {
            _catalog ??= new FavoritesCatalog<Track>(
                async (start, limit) =>
                {
                    var page = await HuaweiApi.FavoritesPageAsync(session, start, limit, _fetch).ConfigureAwait(false);
                    return new FavoritesPageRaw<Track>(page.Tracks, page.EntryIds, page.NextStart, page.HasMore);
                },
                track => track.Id);
            return _catalog;
        }
    }

    private WriteController Writer()
    {
        lock (_accountSync)
        {
            _writer ??= new WriteController(new WriteApiAdapter(this), new JsonIntentStore(_intentDirectory));
            return _writer;
        }
    }

    private static AppError AuthError(string message, bool retryable)
    {
        return new AppError(ErrorKind.Auth, message, retryable);
    }

    private static Result<T> AuthFailure<T>(string message, bool retryable = false)
    {
        return Result<T>.Failure(AuthError(message, retryable));
    }

    private Result<FavoritesPage<Track>> AuthFailure(string message)
    {
        return AuthFailure<FavoritesPage<Track>>(message);
    }

    private static DateTimeOffset ToOffset(long ticks)
    {
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private sealed class WriteApiAdapter(MusicService owner) : IWriteApi
    {
        public async Task<PlaylistList> PlaylistsAsync()
        {
            return await HuaweiApi.PlaylistsAsync(Session(), owner._fetch).ConfigureAwait(false);
        }

        public async Task<bool> FavoriteExistAsync(string id)
        {
            return await HuaweiApi.FavoriteExistAsync(Session(), id, owner._fetch).ConfigureAwait(false);
        }

        public Task SetFavoriteAsync(string id, bool favorite)
        {
            return HuaweiApi.SetFavoriteAsync(Session(), id, favorite, owner._fetch);
        }

        public async Task<string?> CreatePlaylistAsync(string name, IReadOnlyList<string> trackIds)
        {
            return await HuaweiApi.CreatePlaylistAsync(Session(), name, trackIds, owner._fetch).ConfigureAwait(false);
        }

        public Task<PlaylistDetail> PlaylistDetailAsync(string id)
        {
            return HuaweiApi.PlaylistDetailAsync(Session(), id, PlaylistKind.Owned, fetch: owner._fetch);
        }

        public Task UpdateDescriptionAsync(string id, string description)
        {
            return HuaweiApi.UpdatePlaylistDescriptionAsync(Session(), id, description, owner._fetch);
        }

        public Task DeletePlaylistAsync(string id)
        {
            return HuaweiApi.DeletePlaylistAsync(Session(), id, owner._fetch);
        }

        private MusicSession Session()
        {
            return owner._sessionProvider() ?? throw new InvalidOperationException("请先登录华为音乐。");
        }
    }
}

public sealed class JsonIntentStore(string directory) : IWriteIntentStore
{
    public Task<PendingCreateIntent?> LoadAsync()
    {
        return JsonStore.LoadAsync<PendingCreateIntent?>(directory, "write-intent", null);
    }

    public Task SaveAsync(PendingCreateIntent? intent)
    {
        return intent == null
            ? JsonStore.ClearAsync(directory, "write-intent")
            : JsonStore.SaveAsync(
                directory,
                "write-intent",
                JsonSerializer.SerializeToElement(intent, CoreJson.Options));
    }
}
