using System.Text.Json;

namespace HuaweiMusic.Core;

public sealed record SavedQueue(
    IReadOnlyList<Track> Tracks,
    int Index,
    double PositionSeconds,
    bool IsPrivateFm = false);

public static class QueueStore
{
    public const int MaxQueueTracks = 10000;

    private static readonly Quality[] QualityOrder =
        { Quality.Standard, Quality.Hq, Quality.Lossless, Quality.HiRes, Quality.Ultra };

    public static async Task<SavedQueue?> LoadAsync(string directory)
    {
        var stored = await JsonStore.LoadAsync<JsonElement?>(directory, "queue", null).ConfigureAwait(false);
        return stored.HasValue ? FromJson(stored.Value) : null;
    }

    public static async Task SaveAsync(string directory, SavedQueue queue)
    {
        var sanitized = FromJson(JsonSerializer.SerializeToElement(queue, CoreJson.Options));
        if (sanitized == null)
        {
            await JsonStore.ClearAsync(directory, "queue").ConfigureAwait(false);
            return;
        }

        await JsonStore.SaveAsync(directory, "queue", JsonSerializer.SerializeToElement(sanitized, CoreJson.Options))
            .ConfigureAwait(false);
    }

    public static Task ClearAsync(string directory)
    {
        return JsonStore.ClearAsync(directory, "queue");
    }

    public static SavedQueue? FromJson(in JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object
            || !input.TryGetProperty("tracks", out var tracksElement)
            || tracksElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var tracks = new List<Track>();
        foreach (var item in tracksElement.EnumerateArray())
        {
            var track = SanitizeTrack(item);
            if (track != null)
            {
                tracks.Add(track);
                if (tracks.Count >= MaxQueueTracks)
                {
                    break;
                }
            }
        }

        if (tracks.Count == 0)
        {
            return null;
        }

        var index = input.TryGetProperty("index", out var indexElement)
            && indexElement.ValueKind == JsonValueKind.Number
            && indexElement.TryGetInt32(out var parsedIndex)
            && parsedIndex >= 0
            && parsedIndex < tracks.Count
            ? parsedIndex
            : 0;
        var positionSeconds = input.TryGetProperty("positionSeconds", out var positionElement)
            && positionElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(positionElement.GetDouble())
            && positionElement.GetDouble() >= 0
            ? positionElement.GetDouble()
            : 0;
        var isPrivateFm = input.TryGetProperty("isPrivateFm", out var fmElement)
            && fmElement.ValueKind == JsonValueKind.True;
        return new SavedQueue(tracks, index, positionSeconds, isPrivateFm);
    }

    internal static Track? SanitizeTrack(in JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var id = value.TryGetProperty("id", out var idElement) && idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString() ?? string.Empty
            : string.Empty;
        var title = value.TryGetProperty("title", out var titleElement)
            && titleElement.ValueKind == JsonValueKind.String
            ? titleElement.GetString() ?? string.Empty
            : string.Empty;
        if (id.Length == 0 || title.Length == 0 || id.Length > 200)
        {
            return null;
        }

        var artists = new List<ArtistRef>();
        if (value.TryGetProperty("artists", out var artistsElement)
            && artistsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var artist in artistsElement.EnumerateArray())
            {
                var name = artist.ValueKind == JsonValueKind.Object
                    && artist.TryGetProperty("name", out var nameElement)
                    && nameElement.ValueKind == JsonValueKind.String
                    ? nameElement.GetString() ?? string.Empty
                    : string.Empty;
                if (name.Length == 0)
                {
                    continue;
                }

                var artistId = artist.TryGetProperty("id", out var artistIdElement)
                    && artistIdElement.ValueKind == JsonValueKind.String
                    ? artistIdElement.GetString()
                    : null;
                artists.Add(new ArtistRef(artistId, name));
                if (artists.Count >= 10)
                {
                    break;
                }
            }
        }

        AlbumRef? album = null;
        if (value.TryGetProperty("album", out var albumElement)
            && albumElement.ValueKind == JsonValueKind.Object
            && albumElement.TryGetProperty("id", out var albumId)
            && albumId.ValueKind == JsonValueKind.String
            && albumElement.TryGetProperty("title", out var albumTitle)
            && albumTitle.ValueKind == JsonValueKind.String)
        {
            album = new AlbumRef(albumId.GetString()!, albumTitle.GetString()!);
        }

        string? coverUrl = value.TryGetProperty("coverUrl", out var coverElement)
            && coverElement.ValueKind == JsonValueKind.String
            && SafeMediaUrl.IsSafeResourceUrl(coverElement.GetString())
            ? coverElement.GetString()
            : null;

        double? durationSeconds = value.TryGetProperty("durationSeconds", out var durationElement)
            && durationElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(durationElement.GetDouble())
            ? durationElement.GetDouble()
            : null;

        var available = !(value.TryGetProperty("available", out var availableElement)
            && availableElement.ValueKind == JsonValueKind.False);

        return new Track
        {
            Id = id,
            Title = title,
            Artists = artists,
            Album = album,
            CoverUrl = coverUrl,
            DurationSeconds = durationSeconds,
            Available = available,
            Qualities = SanitizeQualities(value),
        };
    }

    private static IReadOnlyList<TrackQualityInfo>? SanitizeQualities(in JsonElement value)
    {
        if (!value.TryGetProperty("qualities", out var qualitiesElement)
            || qualitiesElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var byQuality = new Dictionary<Quality, TrackQualityInfo>();
        foreach (var item in qualitiesElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("quality", out var qualityElement)
                || qualityElement.ValueKind != JsonValueKind.String
                || !TryParseQuality(qualityElement.GetString(), out var quality)
                || byQuality.ContainsKey(quality))
            {
                continue;
            }

            var format = item.TryGetProperty("format", out var formatElement)
                && formatElement.ValueKind == JsonValueKind.String
                && formatElement.GetString() is { Length: > 0 } formatValue
                ? formatValue
                : null;
            double? fileSize = item.TryGetProperty("fileSize", out var fileSizeElement)
                && fileSizeElement.ValueKind == JsonValueKind.Number
                && double.IsFinite(fileSizeElement.GetDouble())
                && fileSizeElement.GetDouble() >= 0
                ? fileSizeElement.GetDouble()
                : null;
            byQuality[quality] = new TrackQualityInfo(quality, format, fileSize);
        }

        if (byQuality.Count == 0)
        {
            return null;
        }

        return QualityOrder.Where(byQuality.ContainsKey).Select(quality => byQuality[quality]).ToList();
    }

    private static bool TryParseQuality(string? text, out Quality quality)
    {
        switch (text)
        {
            case "standard":
                quality = Quality.Standard;
                return true;
            case "hq":
                quality = Quality.Hq;
                return true;
            case "lossless":
                quality = Quality.Lossless;
                return true;
            case "hiRes":
            case "hires":
                quality = Quality.HiRes;
                return true;
            case "ultra":
                quality = Quality.Ultra;
                return true;
            default:
                quality = default;
                return false;
        }
    }
}
