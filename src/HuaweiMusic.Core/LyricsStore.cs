using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class LyricsStore
{
    private const int MaxLines = 4000;
    private const int MaxLineText = 2000;
    private const int MaxSegments = 400;
    private const int MaxMetaText = 200;

    static LyricsStore()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static string CacheKey(string? trackId)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(trackId ?? string.Empty));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }

    public static string DecodeLyricsFile(byte[] buffer)
    {
        if (buffer == null || buffer.Length == 0)
        {
            return string.Empty;
        }

        if (buffer.Length >= 2 && buffer[0] == 0xff && buffer[1] == 0xfe)
        {
            return Encoding.Unicode.GetString(buffer, 2, buffer.Length - 2);
        }

        if (buffer.Length >= 2 && buffer[0] == 0xfe && buffer[1] == 0xff)
        {
            var swapped = buffer[2..];
            for (var index = 0; index + 1 < swapped.Length; index += 2)
            {
                (swapped[index], swapped[index + 1]) = (swapped[index + 1], swapped[index]);
            }

            return Encoding.Unicode.GetString(swapped);
        }

        if (buffer.Length >= 3 && buffer[0] == 0xef && buffer[1] == 0xbb && buffer[2] == 0xbf)
        {
            return Encoding.UTF8.GetString(buffer, 3, buffer.Length - 3);
        }

        var utf8 = Encoding.UTF8.GetString(buffer);
        if (!utf8.Contains('\uFFFD'))
        {
            return utf8;
        }

        try
        {
            return Encoding.GetEncoding(936).GetString(buffer);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return utf8;
        }
    }

    public static LyricsDoc? SanitizeLyricsDoc(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } root)
        {
            return null;
        }

        if (!root.TryGetProperty("synced", out var syncedElement)
            || syncedElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }

        if (!root.TryGetProperty("lines", out var linesElement) || linesElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var lines = new List<LyricLine>();
        foreach (var lineElement in linesElement.EnumerateArray())
        {
            if (lines.Count >= MaxLines)
            {
                break;
            }

            if (lineElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!lineElement.TryGetProperty("text", out var textElement) || textElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var text = Truncate(textElement.GetString() ?? string.Empty, MaxLineText);
            double? timeMs = null;
            if (lineElement.TryGetProperty("timeMs", out var timeElement) && timeElement.ValueKind == JsonValueKind.Number)
            {
                var time = timeElement.GetDouble();
                if (double.IsFinite(time) && time >= 0)
                {
                    timeMs = time;
                }
            }

            string? translation = null;
            if (lineElement.TryGetProperty("translation", out var translationElement)
                && translationElement.ValueKind == JsonValueKind.String)
            {
                var candidate = translationElement.GetString() ?? string.Empty;
                if (candidate.Length > 0)
                {
                    translation = Truncate(candidate, MaxLineText);
                }
            }

            IReadOnlyList<LyricSegment>? segments = null;
            if (lineElement.TryGetProperty("segments", out var segmentsElement)
                && segmentsElement.ValueKind == JsonValueKind.Array)
            {
                var list = new List<LyricSegment>();
                foreach (var segmentElement in segmentsElement.EnumerateArray())
                {
                    if (list.Count >= MaxSegments)
                    {
                        break;
                    }

                    if (segmentElement.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (!segmentElement.TryGetProperty("text", out var segmentTextElement)
                        || segmentTextElement.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    double? segmentTime = null;
                    if (segmentElement.TryGetProperty("timeMs", out var segmentTimeElement)
                        && segmentTimeElement.ValueKind == JsonValueKind.Number)
                    {
                        var segmentTimeValue = segmentTimeElement.GetDouble();
                        if (double.IsFinite(segmentTimeValue))
                        {
                            segmentTime = segmentTimeValue;
                        }
                    }

                    double? segmentDuration = null;
                    if (segmentElement.TryGetProperty("durationMs", out var segmentDurationElement)
                        && segmentDurationElement.ValueKind == JsonValueKind.Number)
                    {
                        var segmentDurationValue = segmentDurationElement.GetDouble();
                        if (double.IsFinite(segmentDurationValue) && segmentDurationValue > 0)
                        {
                            segmentDuration = segmentDurationValue;
                        }
                    }

                    list.Add(new LyricSegment(
                        segmentTime,
                        Truncate(segmentTextElement.GetString() ?? string.Empty, MaxLineText),
                        segmentDuration));
                }

                if (list.Count > 0)
                {
                    segments = list;
                }
            }

            double? lineDuration = null;
            if (lineElement.TryGetProperty("durationMs", out var lineDurationElement)
                && lineDurationElement.ValueKind == JsonValueKind.Number)
            {
                var lineDurationValue = lineDurationElement.GetDouble();
                if (double.IsFinite(lineDurationValue) && lineDurationValue > 0)
                {
                    lineDuration = lineDurationValue;
                }
            }

            lines.Add(new LyricLine(timeMs, text, translation, segments, lineDuration));
        }

        if (lines.Count == 0)
        {
            return null;
        }

        return new LyricsDoc(
            syncedElement.GetBoolean(),
            lines,
            MetaValue(root, "source"),
            MetaValue(root, "matchedTitle"),
            MetaValue(root, "matchedArtist"));
    }

    private static string? MetaValue(in JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var candidate = element.GetString() ?? string.Empty;
        return candidate.Length > 0 ? Truncate(candidate, MaxMetaText) : null;
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
