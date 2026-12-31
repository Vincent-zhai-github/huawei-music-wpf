using System.Text.Json;

namespace HuaweiMusic.Core;

public static class DownloadStore
{
    public const int MaxEntries = 200;

    public static async Task<IReadOnlyList<DownloadRecord>> LoadAsync(string directory)
    {
        var stored = await JsonStore.LoadAsync<JsonElement?>(directory, "downloads", null).ConfigureAwait(false);
        if (stored is not { ValueKind: JsonValueKind.Object } element
            || !element.TryGetProperty("records", out var recordsElement)
            || recordsElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<DownloadRecord>();
        }

        var records = new List<DownloadRecord>();
        foreach (var item in recordsElement.EnumerateArray())
        {
            var record = SanitizeRecord(item);
            if (record != null)
            {
                records.Add(record);
            }
        }

        return Trim(records);
    }

    public static Task SaveAsync(string directory, IReadOnlyList<DownloadRecord> records)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["records"] = Trim(records.ToList())
                .Select(record => JsonSerializer.SerializeToElement(record, CoreJson.Options))
                .ToList(),
        };
        return JsonStore.SaveAsync(directory, "downloads", payload);
    }

    public static IReadOnlyList<DownloadRecord> Trim(List<DownloadRecord> records)
    {
        if (records.Count <= MaxEntries)
        {
            return records;
        }

        return records
            .OrderByDescending(record => record.FinishedAt)
            .Take(MaxEntries)
            .OrderBy(record => record.FinishedAt)
            .ToList();
    }

    internal static DownloadRecord? SanitizeRecord(in JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var trackId = value.TryGetProperty("trackId", out var idElement)
            && idElement.ValueKind == JsonValueKind.String
            ? idElement.GetString() ?? string.Empty
            : string.Empty;
        if (trackId.Length == 0 || trackId.Length > 200)
        {
            return null;
        }

        var title = value.TryGetProperty("title", out var titleElement)
            && titleElement.ValueKind == JsonValueKind.String
            ? titleElement.GetString() ?? string.Empty
            : string.Empty;
        var artist = value.TryGetProperty("artist", out var artistElement)
            && artistElement.ValueKind == JsonValueKind.String
            ? artistElement.GetString() ?? string.Empty
            : string.Empty;
        var filePath = value.TryGetProperty("filePath", out var fileElement)
            && fileElement.ValueKind == JsonValueKind.String
            && fileElement.GetString() is { Length: > 0 } path
            ? path
            : null;
        var bytes = value.TryGetProperty("bytes", out var bytesElement)
            && bytesElement.ValueKind == JsonValueKind.Number
            && bytesElement.TryGetInt64(out var parsedBytes)
            && parsedBytes >= 0
            ? parsedBytes
            : 0;
        var finishedAt = value.TryGetProperty("finishedAt", out var finishedElement)
            && finishedElement.ValueKind == JsonValueKind.Number
            && finishedElement.TryGetInt64(out var parsedFinished)
            && parsedFinished > 0
            ? parsedFinished
            : 0;
        var success = value.TryGetProperty("success", out var successElement)
            && successElement.ValueKind == JsonValueKind.True;
        var error = value.TryGetProperty("error", out var errorElement)
            && errorElement.ValueKind == JsonValueKind.String
            && errorElement.GetString() is { Length: > 0 } message
            ? message.Length > 300 ? message[..300] : message
            : null;
        Quality? quality = null;
        if (value.TryGetProperty("quality", out var qualityElement)
            && qualityElement.ValueKind == JsonValueKind.String
            && TryParseQuality(qualityElement.GetString(), out var parsedQuality))
        {
            quality = parsedQuality;
        }

        if (finishedAt == 0)
        {
            return null;
        }

        return new DownloadRecord(trackId, title, artist, quality, filePath, bytes, finishedAt, success, error);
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
            case "ultra":
                quality = Quality.Lossless;
                return true;
            case "hiRes":
            case "hires":
                quality = Quality.HiRes;
                return true;
            default:
                quality = default;
                return false;
        }
    }
}
