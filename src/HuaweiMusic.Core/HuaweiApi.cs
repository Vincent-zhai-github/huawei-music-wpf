using System.Globalization;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class HuaweiApi
{
    private const int PageLimit = 50;
    private const int DiscoveryPageLimit = 200;
    private const int DiscoveryPageCap = 10;

    public static List<Track> TracksFromFavorites(in JsonElement response)
    {
        return Library.TracksFrom(Library.Nullish(response, "favoriteInfos"));
    }

    public static async Task<FavoritesPage> FavoritesPageAsync(
        MusicSession session, int start = 0, int limit = PageLimit,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(session, fetch)
            .Favorites(start, limit, cancellationToken: cancellationToken);
        var tracks = TracksFromFavorites(response);
        var infos = Library.Nullish(response, "favoriteInfos");
        var itemCount = infos.ValueKind == JsonValueKind.Array ? infos.GetArrayLength() : 0;
        var entryIds = new List<string>();
        if (infos.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in infos.EnumerateArray())
            {
                if (IdOf(Library.Nullish(entry, "contentID")) is { } value)
                {
                    entryIds.Add(value);
                }
            }
        }

        return new FavoritesPage(tracks, entryIds, start + limit, itemCount == limit);
    }

    public static async Task<PlaylistList> PlaylistsAsync(
        MusicSession session, HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var client = new MusicClient(session, fetch);
        var entries = new List<JsonElement>();
        var seenEntryIds = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        var truncated = true;
        for (var page = 0; page < DiscoveryPageCap; page += 1)
        {
            var response = await client.Library(start, DiscoveryPageLimit, cancellationToken);
            var items = Library.Nullish(response, "favoriteInfos");
            var itemCount = items.ValueKind == JsonValueKind.Array ? items.GetArrayLength() : 0;
            var fresh = 0;
            if (items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var key = $"{Library.ContentTypeOf(item) ?? ""}:{Library.StringOf(Library.Nullish(item, "contentID")) ?? ""}";
                    if (!key.EndsWith(':') && seenEntryIds.Add(key))
                    {
                        fresh += 1;
                        entries.Add(item);
                    }
                }
            }

            start += DiscoveryPageLimit;
            if (itemCount < DiscoveryPageLimit || fresh == 0)
            {
                truncated = false;
                break;
            }
        }

        return new PlaylistList(Library.PlaylistsFromLibraryEntries(entries), truncated);
    }

    public static async Task<PlaylistDetail> PlaylistDetailAsync(
        MusicSession session, string playlistId, PlaylistKind kind,
        int start = 0, int limit = PageLimit, HttpFetch? fetch = null,
        CancellationToken cancellationToken = default)
    {
        var client = new MusicClient(session, fetch);
        Library.PlaylistTracksResult parsed;
        if (kind == PlaylistKind.Owned)
        {
            parsed = Library.TracksFromPlaylistDetail(
                await client.PlaylistDetail(playlistId, start, limit, cancellationToken));
        }
        else if (kind == PlaylistKind.Collected)
        {
            parsed = Library.TracksFromPublicPlaylist(
                await client.PublicPlaylist(playlistId, start, limit, cancellationToken));
        }
        else if (kind == PlaylistKind.Chart)
        {
            parsed = Library.TracksFromChartDetail(
                await client.ChartDetail(playlistId, start, limit, cancellationToken));
        }
        else
        {
            throw new InvalidOperationException("暂不支持该类型的歌单详情");
        }

        if (parsed.Playlist == null)
        {
            if (kind == PlaylistKind.Chart && start > 0 && parsed.ItemCount == 0)
            {
                return new PlaylistDetail(
                    new Playlist(playlistId, "", null, null, PlaylistKind.Chart, null),
                    Array.Empty<Track>(),
                    start + limit,
                    false);
            }

            throw new InvalidOperationException("歌单信息不完整，无法显示");
        }

        var playlist = parsed.Playlist with { Kind = kind };
        var hasMore = kind == PlaylistKind.Chart && playlist.Count is { } total && total > 0
            ? start + parsed.ItemCount < total
            : parsed.ItemCount == limit;
        return new PlaylistDetail(playlist, parsed.Tracks, start + limit, hasMore);
    }

    public static async Task<OperationPage> OperationPageAsync(
        int pageType, bool hasRecommend = false, HttpFetch? fetch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(null, fetch)
            .OperationPage(pageType, hasRecommend, cancellationToken).ConfigureAwait(false);
        return Library.OperationPageFrom(response, pageType);
    }

    public static async Task<SearchPage> SearchAsync(
        MusicSession session, string query, int start = 0, int limit = 20,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var page = Library.SearchPageFrom(
            await new MusicClient(session, fetch).Search(query, start, limit, cancellationToken));
        return new SearchPage(page.Tracks, page.Total, start + limit, page.HasNext);
    }

    public static async Task<HistoryPage> HistoryAsync(
        MusicSession session, HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var tracks = Library.HistoryFrom(await new MusicClient(session, fetch).Recent(cancellationToken));
        return new HistoryPage(tracks);
    }

    public static async Task<DailyRecommendPage> DailyRecommendAsync(
        MusicSession session, string? clientVersion = null, HttpFetch? fetch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(session, fetch)
            .DailyRecommend(clientVersion, cancellationToken).ConfigureAwait(false);
        return Library.DailyRecommendFrom(response);
    }

    public static async Task<PrivateFmBatch> PrivateFmAsync(
        MusicSession session,
        bool initial = true,
        PrivateFmFeedback? feedback = null,
        HttpFetch? fetch = null,
        CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(session, fetch)
            .PrivateFm(initial, feedback, cancellationToken).ConfigureAwait(false);
        return Library.PrivateFmFrom(response);
    }

    public static async Task<AlbumDetail> AlbumAsync(
        MusicSession session, string albumId, int start = 0, int limit = PageLimit,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var parsed = Library.AlbumFrom(
            await new MusicClient(session, fetch).Album(albumId, start, limit, cancellationToken));
        return new AlbumDetail(parsed.Album, parsed.Tracks, start + limit, parsed.ItemCount == limit);
    }

    public static async Task<ArtistDetail> ArtistAsync(
        MusicSession session, string artistId,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var parsed = Library.ArtistFrom(
            await new MusicClient(session, fetch).Artist(artistId, cancellationToken: cancellationToken));
        return new ArtistDetail(parsed.Artist, parsed.Tracks, parsed.Albums);
    }

    public static async Task<bool> FavoriteExistAsync(
        MusicSession session, string trackId,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(session, fetch).FavoriteExist(trackId, cancellationToken);
        var text = Library.StringOf(Library.Nullish(response, "exist"));
        if (text != "0" && text != "1")
        {
            throw new InvalidOperationException("服务端未确认收藏状态");
        }

        return text == "1";
    }

    public static Task SetFavoriteAsync(
        MusicSession session, string trackId, bool favorite,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        return new MusicClient(session, fetch).SetFavorite(trackId, favorite, cancellationToken);
    }

    public static string UtcTimestamp14(DateTime? now = null)
    {
        var at = now?.ToUniversalTime() ?? DateTime.UtcNow;
        return $"{at.Year:D4}{at.Month:D2}{at.Day:D2}{at.Hour:D2}{at.Minute:D2}{at.Second:D2}";
    }

    public static Task CreateRecentPlayAsync(
        MusicSession session, RecentPlayInput entry,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var duration = Math.Max(0, Math.Floor(entry.ListenedSeconds));
        double? songDuration = entry.SongDurationSeconds != null
            && double.IsFinite(entry.SongDurationSeconds.Value)
            && entry.SongDurationSeconds.Value > 0
            ? Math.Ceiling(entry.SongDurationSeconds.Value)
            : null;
        var record = new RecentPlayEntry(
            entry.TrackId,
            entry.TrackId,
            "1",
            entry.Title,
            "1",
            duration,
            UtcTimestamp14(),
            1,
            songDuration);
        return new MusicClient(session, fetch).CreateRecentPlay([record], cancellationToken);
    }

    public static async Task<string?> CreatePlaylistAsync(
        MusicSession session, string name, IReadOnlyList<string> trackIds,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(session, fetch)
            .CreatePlaylist(name, trackIds, UtcTimestamp14(), cancellationToken);
        return IdOf(Library.Nullish(response, "playListID")) ?? IdOf(Library.Nullish(response, "playlistID"));
    }

    public static Task UpdatePlaylistDescriptionAsync(
        MusicSession session, string playlistId, string description,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        return new MusicClient(session, fetch).UpdatePlaylistDescription(playlistId, description, cancellationToken);
    }

    public static Task DeletePlaylistAsync(
        MusicSession session, string playlistId,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        return new MusicClient(session, fetch).DeletePlaylist(playlistId, cancellationToken);
    }

    public static async Task<Playback> ResolvePlaybackAsync(
        MusicSession session, string trackId, Quality quality,
        HttpFetch? fetch = null, CancellationToken cancellationToken = default)
    {
        var response = await new MusicClient(session, fetch)
            .ResolvePlayback(trackId, QualityName(quality), cancellationToken);
        var url = IdOf(Library.Nullish(response, "fileURL"));
        if (url == null)
        {
            throw new InvalidOperationException("服务端未返回安全的音频地址（缺少音频地址）");
        }

        if (!SafeMediaUrl.IsSafeMediaUrl(url))
        {
            throw new InvalidOperationException($"服务端未返回安全的音频地址（{SafeMediaUrl.DescribeRejection(url)}）");
        }

        var actual = TrackQuality.ConfirmedPlaybackQuality(Library.Nullish(response, "playQuality"));
        var duration = NumberOf(Library.Nullish(Library.Nullish(response, "songInfo"), "duration"));
        return new Playback(url, actual, IdOf(Library.Nullish(response, "type")), duration);
    }

    private static string? IdOf(in JsonElement element)
    {
        return element.ValueKind == JsonValueKind.String && element.GetString() is { Length: > 0 } value
            ? value
            : null;
    }

    private static double? NumberOf(in JsonElement element)
    {
        double? value = element.ValueKind switch
        {
            JsonValueKind.Number => ParseDouble(element.GetRawText()),
            JsonValueKind.String => ParseDouble(element.GetString()),
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => null,
        };
        return value != null && double.IsFinite(value.Value) && value.Value >= 0 ? value : null;
    }

    private static double? ParseDouble(string? raw)
    {
        if (raw == null)
        {
            return null;
        }

        if (raw.Trim().Length == 0)
        {
            return 0;
        }

        return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static string QualityName(Quality quality)
    {
        return quality switch
        {
            Quality.Standard => "standard",
            Quality.Hq => "hq",
            Quality.Lossless => "lossless",
            _ => "ultra",
        };
    }
}
