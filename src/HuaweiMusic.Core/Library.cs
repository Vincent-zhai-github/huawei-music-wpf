using System.Globalization;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class Library
{
    private const string SongContentType = "1";

    private static readonly HashSet<string> ExposedQualityCodes = new() { "1", "2", "3", "5", "6" };

    public sealed record PlaylistTracksResult(Playlist? Playlist, IReadOnlyList<Track> Tracks, int ItemCount);

    public sealed record SearchPageParsed(IReadOnlyList<Track> Tracks, int ItemCount, double? Total, bool HasNext);

    public sealed record AlbumResult(AlbumSummary Album, IReadOnlyList<Track> Tracks, int ItemCount);

    public sealed record ArtistResult(ArtistSummary Artist, IReadOnlyList<Track> Tracks, IReadOnlyList<AlbumEntry> Albums);

    internal static string? Text(in JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = element.GetString();
        return string.IsNullOrWhiteSpace(raw) ? null : raw!.Trim();
    }

    internal static double? Numeric(in JsonElement element)
    {
        string? raw;
        if (element.ValueKind == JsonValueKind.Number)
        {
            raw = element.GetRawText();
        }
        else if (element.ValueKind == JsonValueKind.String)
        {
            raw = element.GetString();
            if (raw == null || raw.Length == 0)
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return null;
        }

        return double.IsFinite(parsed) && parsed >= 0 ? parsed : null;
    }

    internal static string? StringOf(in JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    internal static JsonElement Nullish(in JsonElement element, params string[] names)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var name in names)
            {
                if (element.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null)
                {
                    return value;
                }
            }
        }

        return default;
    }

    private static int ListCount(in JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Array ? element.GetArrayLength() : 0;
    }

    private static List<ArtistRef> ArtistsFrom(in JsonElement element, bool nameOnly = false)
    {
        var artists = new List<ArtistRef>();
        if (!nameOnly)
        {
            var pairs = Nullish(element, "artistNamePairs");
            if (pairs.ValueKind == JsonValueKind.Array)
            {
                foreach (var pair in pairs.EnumerateArray())
                {
                    var name = Text(Nullish(pair, "artistName", "name"));
                    if (name == null)
                    {
                        continue;
                    }

                    artists.Add(new ArtistRef(Text(Nullish(pair, "artistID", "id")), name));
                }
            }
        }

        if (artists.Count != 0)
        {
            return artists;
        }

        var fallback = nameOnly
            ? Text(Nullish(element, "artistName"))
            : Text(Nullish(element, "artistName", "singerName"));
        if (fallback == null)
        {
            return artists;
        }

        if (nameOnly)
        {
            artists.Add(new ArtistRef(null, fallback));
            return artists;
        }

        var ids = new List<string>();
        var raw = Nullish(element, "artistID");
        if (raw.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in raw.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } id)
                {
                    ids.Add(id);
                }
            }
        }

        artists.Add(ids.Count == 1 ? new ArtistRef(ids[0], fallback) : new ArtistRef(null, fallback));
        return artists;
    }

    private static string? CoverFrom(in JsonElement element)
    {
        var picture = Nullish(element, "picture");
        foreach (var name in new[] { "bigImgURL", "middleImgURL", "smallImgURL" })
        {
            if (picture.ValueKind == JsonValueKind.Object
                && Text(Nullish(picture, name)) is { } candidate
                && SafeMediaUrl.IsSafeResourceUrl(candidate))
            {
                return candidate;
            }
        }

        foreach (var name in new[] { "coverUrl", "cover" })
        {
            if (Text(Nullish(element, name)) is { } candidate && SafeMediaUrl.IsSafeResourceUrl(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static List<TrackQualityInfo>? QualitiesFrom(in JsonElement element)
    {
        var ex = Nullish(element, "contentExInfo");
        if (ex.ValueKind == JsonValueKind.String)
        {
            try
            {
                using var parsed = JsonDocument.Parse(ex.GetString()!);
                ex = parsed.RootElement.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if (ex.ValueKind != JsonValueKind.Object || !ex.TryGetProperty("completeFileInfos", out var raw))
        {
            return null;
        }

        List<KeyValuePair<string, JsonElement>> entries;
        if (raw.ValueKind == JsonValueKind.Array)
        {
            entries = [];
            foreach (var info in raw.EnumerateArray())
            {
                entries.Add(new KeyValuePair<string, JsonElement>(StringOf(Nullish(info, "quality")) ?? "", info));
            }
        }
        else if (raw.ValueKind == JsonValueKind.Object)
        {
            entries = [];
            foreach (var property in raw.EnumerateObject())
            {
                entries.Add(new KeyValuePair<string, JsonElement>(property.Name, property.Value));
            }
        }
        else
        {
            return null;
        }

        var qualities = new List<TrackQualityInfo>();
        var seenQualities = new HashSet<Quality>();
        foreach (var (code, info) in entries)
        {
            if (!ExposedQualityCodes.Contains(code))
            {
                continue;
            }

            var quality = Qualities.QualityFromCode(code);
            if (quality == null || info.ValueKind != JsonValueKind.Object || !seenQualities.Add(quality.Value))
            {
                continue;
            }

            qualities.Add(new TrackQualityInfo(
                quality.Value,
                Text(Nullish(info, "format", "mediaFileType")),
                Numeric(Nullish(info, "fileSize"))));
        }

        if (qualities.Count == 0)
        {
            return null;
        }

        qualities.Sort((a, b) =>
            Array.IndexOf(Qualities.Order, a.Quality).CompareTo(Array.IndexOf(Qualities.Order, b.Quality)));
        return qualities;
    }

    private static AlbumRef? AlbumRefOf(in JsonElement element)
    {
        var id = Text(Nullish(element, "albumID", "albumId"));
        var title = Text(Nullish(element, "albumName"));
        if (id == null || title == null)
        {
            var pair = Nullish(element, "albumNamePair");
            if (pair.ValueKind == JsonValueKind.Object)
            {
                id ??= Text(Nullish(pair, "id", "albumID"));
                title ??= Text(Nullish(pair, "name", "albumName"));
            }
        }

        return id != null && title != null ? new AlbumRef(id, title) : null;
    }

    public static Track? TrackFrom(in JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var id = Text(Nullish(element, "contentID", "contentId", "songCode"));
        var title = Text(Nullish(element, "contentName", "songName"));
        if (id == null || title == null)
        {
            return null;
        }

        return new Track
        {
            Id = id,
            Title = title,
            Artists = ArtistsFrom(element),
            Album = AlbumRefOf(element),
            CoverUrl = CoverFrom(element),
            DurationSeconds = Numeric(Nullish(element, "duration")),
            Available = !element.TryGetProperty("status", out var status)
                || status.ValueKind == JsonValueKind.Null
                || StringOf(status) == "1",
            Qualities = QualitiesFrom(element),
        };
    }

    public static List<Track> TracksFrom(in JsonElement element)
    {
        var tracks = new List<Track>();
        if (element.ValueKind != JsonValueKind.Array)
        {
            return tracks;
        }

        foreach (var item in element.EnumerateArray())
        {
            var track = TrackFrom(item);
            if (track != null)
            {
                tracks.Add(track);
            }
        }

        return tracks;
    }

    public static string? ContentTypeOf(in JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("contentType", out var raw)
            || raw.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return StringOf(raw);
    }

    public static Playlist? PlaylistFrom(in JsonElement element, string? forcedContentType = null)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var id = Text(Nullish(element, "contentID", "contentId", "musicListID"));
        var title = Text(Nullish(element, "contentName", "name"));
        if (id == null || title == null)
        {
            return null;
        }

        var contentType = forcedContentType ?? ContentTypeOf(element);
        var kind = contentType switch
        {
            "4" => PlaylistKind.Collected,
            "5" => PlaylistKind.Owned,
            "7" => PlaylistKind.Chart,
            _ => PlaylistKind.Unknown,
        };
        var description = Nullish(element, "listDesc", "description");
        return new Playlist(
            id,
            title,
            CoverFrom(element),
            Numeric(Nullish(element, "totalCount", "songCount", "count")),
            kind,
            description.ValueKind == JsonValueKind.String ? description.GetString() : null);
    }

    public static OperationPage OperationPageFrom(in JsonElement response, int pageType)
    {
        var columns = new List<OperationColumn>();
        var containers = Nullish(response, "columnInfoExs");
        if (containers.ValueKind != JsonValueKind.Array)
        {
            return new OperationPage(pageType, columns);
        }

        foreach (var container in containers.EnumerateArray())
        {
            var info = Nullish(container, "columnInfo");
            var id = Text(Nullish(info, "contentID")) ?? "";
            var title = Text(Nullish(info, "contentName")) ?? "";
            var contentType = StringOf(Nullish(info, "contentType")) ?? "";
            var items = OperationItemsFrom(container, contentType == "8");
            if (title.Length == 0 || items.Count == 0)
            {
                continue;
            }

            columns.Add(new OperationColumn(id, title, contentType, items));
        }

        return new OperationPage(pageType, columns);
    }

    private static List<OperationItem> OperationItemsFrom(in JsonElement container, bool bannerColumn)
    {
        var items = new List<OperationItem>();
        var entries = Nullish(container, "contentSimpleInfos");
        if (entries.ValueKind != JsonValueKind.Array)
        {
            return items;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (OperationItemFrom(entry, bannerColumn) is { } item)
            {
                items.Add(item);
            }
        }

        return items;
    }

    private static OperationItem? OperationItemFrom(in JsonElement element, bool bannerColumn)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var id = Text(Nullish(element, "contentID", "contentId", "songCode"));
        var title = Text(Nullish(element, "contentName", "songName"));
        if (id == null || title == null)
        {
            return null;
        }

        if (element.TryGetProperty("status", out var status)
            && status.ValueKind != JsonValueKind.Null
            && StringOf(status) != "1")
        {
            return null;
        }

        var contentType = StringOf(Nullish(element, "contentType")) ?? "";
        var kind = bannerColumn ? OperationItemKind.Banner : contentType switch
        {
            "1" => OperationItemKind.Song,
            "2" => OperationItemKind.Album,
            "4" or "5" => OperationItemKind.Playlist,
            "7" => OperationItemKind.Chart,
            "8" => OperationItemKind.Banner,
            _ => OperationItemKind.Other,
        };
        var artist = Text(Nullish(element, "artistName"));
        var subtitle = Text(Nullish(element, "subTitle"));
        var description = Text(Nullish(element, "description"));
        return new OperationItem(
            id,
            title,
            kind == OperationItemKind.Song && artist != null ? artist : subtitle,
            CoverFrom(element),
            description,
            kind,
            Numeric(Nullish(element, "times")),
            Numeric(Nullish(element, "totalCount", "songCount")));
    }

    private static string? LibraryEntryIdOf(in JsonElement element)
    {
        return StringOf(Nullish(element, "contentID", "contentId", "musicListID"));
    }

    public static List<Playlist> PlaylistsFromLibraryEntries(IReadOnlyList<JsonElement> entries)
    {
        var seen = new HashSet<string>();
        var playlists = new List<Playlist>();
        foreach (var entry in entries)
        {
            var contentType = ContentTypeOf(entry);
            if (contentType == SongContentType)
            {
                continue;
            }

            var key = $"{contentType}:{LibraryEntryIdOf(entry)}";
            if (!seen.Add(key))
            {
                continue;
            }

            var playlist = PlaylistFrom(entry);
            if (playlist != null)
            {
                playlists.Add(playlist);
            }
        }

        return playlists;
    }

    public static PlaylistTracksResult TracksFromPlaylistDetail(in JsonElement response)
    {
        var detail = Nullish(response, "playListInfoEx");
        var info = Nullish(detail, "playListInfo");
        var playlist = PlaylistFrom(info, "5");
        var songs = Nullish(detail, "playListSongInfoList");
        return new PlaylistTracksResult(playlist, TracksFrom(songs), ListCount(songs));
    }

    public static PlaylistTracksResult TracksFromPublicPlaylist(in JsonElement response)
    {
        var detail = Nullish(response, "musicListInfoEx");
        var musicListDetail = Nullish(detail, "musicListDetail");
        var contentType = ContentTypeOf(musicListDetail) ?? "4";
        var playlist = PlaylistFrom(musicListDetail, contentType);
        var songs = Nullish(detail, "songSimpleInfos");
        return new PlaylistTracksResult(playlist, TracksFrom(songs), ListCount(songs));
    }

    public static PlaylistTracksResult TracksFromChartDetail(in JsonElement response)
    {
        var detail = Nullish(response, "chartInfoEx");
        var info = Nullish(detail, "chartInfo");
        var playlist = PlaylistFrom(info, "7");
        var songs = Nullish(detail, "songSimpleInfos");
        return new PlaylistTracksResult(playlist, TracksFrom(songs), ListCount(songs));
    }

    public static SearchPageParsed SearchPageFrom(in JsonElement response)
    {
        var songs = Nullish(response, "songSimpleInfos");
        return new SearchPageParsed(
            TracksFrom(songs),
            ListCount(songs),
            Numeric(Nullish(response, "totalNum")),
            StringOf(Nullish(response, "hasNextPage")) == "1");
    }

    public static List<Track> HistoryFrom(in JsonElement response)
    {
        return TracksFrom(Nullish(response, "contentSimpleInfos"));
    }

    public static DailyRecommendPage DailyRecommendFrom(in JsonElement response)
    {
        var info = Nullish(response, "contentSimpleInfo");
        var tracks = TracksFrom(Nullish(response, "dailyRecInfos", "songSimpleInfos"));
        var title = Text(Nullish(info, "contentName", "name")) ?? "每日30首";
        var description = Text(Nullish(info, "description", "subTitle"));
        var cover = CoverFrom(info) ?? tracks.FirstOrDefault(track => !string.IsNullOrEmpty(track.CoverUrl))?.CoverUrl;
        return new DailyRecommendPage(title, description, cover, tracks);
    }

    public static PrivateFmBatch PrivateFmFrom(in JsonElement response)
    {
        return new PrivateFmBatch(TracksFrom(Nullish(response, "listRcmInfos", "songSimpleInfos")));
    }

    public static AlbumResult AlbumFrom(in JsonElement response)
    {
        var detail = Nullish(response, "albumInfoEx");
        var songs = Nullish(detail, "songSimpleInfos");
        var info = Nullish(detail, "albumInfo");
        var album = new AlbumSummary(
            Text(Nullish(info, "albumCode", "albumID")) ?? "",
            Text(Nullish(info, "albumName")) ?? "",
            CoverFrom(info),
            Numeric(Nullish(info, "songCount", "totalCount")),
            ArtistsFrom(info, nameOnly: true));
        return new AlbumResult(album, TracksFrom(songs), ListCount(songs));
    }

    public static ArtistResult ArtistFrom(in JsonElement response)
    {
        var detail = Nullish(response, "artistInfoEx");
        var info = Nullish(detail, "artistInfo");
        var albums = new List<AlbumEntry>();
        var albumInfos = Nullish(detail, "albumSimpleInfos");
        if (albumInfos.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in albumInfos.EnumerateArray())
            {
                var id = Text(Nullish(entry, "albumCode", "albumID")) ?? "";
                var title = Text(Nullish(entry, "albumName")) ?? "";
                if (id.Length == 0 || title.Length == 0)
                {
                    continue;
                }

                albums.Add(new AlbumEntry(id, title, CoverFrom(entry), Numeric(Nullish(entry, "songCount"))));
            }
        }

        var artist = new ArtistSummary(
            Text(Nullish(info, "artistCode", "artistID")) ?? "",
            Text(Nullish(info, "artistName")) ?? "",
            CoverFrom(info));
        return new ArtistResult(artist, TracksFrom(Nullish(detail, "songSimpleInfos")), albums);
    }
}
