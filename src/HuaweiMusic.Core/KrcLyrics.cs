using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public static class KrcDecoder
{
    private static readonly byte[] Key =
    [
        0x40, 0x47, 0x61, 0x77, 0x5e, 0x32, 0x74, 0x47,
        0x51, 0x36, 0x31, 0x2d, 0xce, 0xd2, 0x6e, 0x69,
    ];

    private static readonly byte[] Magic = "krc1"u8.ToArray();

    public static bool LooksLikeKrc(ReadOnlySpan<byte> data)
    {
        return data.Length > Magic.Length && data[..Magic.Length].SequenceEqual(Magic);
    }

    public static string? Decode(ReadOnlySpan<byte> data)
    {
        if (!LooksLikeKrc(data))
        {
            return null;
        }

        var payload = data[Magic.Length..].ToArray();
        for (var index = 0; index < payload.Length; index++)
        {
            payload[index] ^= Key[index % Key.Length];
        }

        return TryInflate(payload, 0) ?? TryInflate(payload, 4);
    }

    private static string? TryInflate(byte[] payload, int skip)
    {
        if (payload.Length <= skip)
        {
            return null;
        }

        try
        {
            using var input = new MemoryStream(payload, skip, payload.Length - skip);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            if (output.Length == 0)
            {
                return null;
            }

            var text = Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF');
            return text.Trim().Length > 0 ? text : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }
}

public static class KrcParser
{
    private static readonly Regex LineStamp = new(@"^\[(\d{1,9}),(\d{1,9})\]", RegexOptions.Compiled);

    private static readonly Regex WordMark = new(@"<(\d{1,9}),(\d{1,9})(?:,-?\d{1,3})?>", RegexOptions.Compiled);

    private static readonly Regex MetaLine = new(@"^\[[A-Za-z]+:.*\]$", RegexOptions.Compiled);

    private static readonly Regex OffsetHeader =
        new(@"^\[offset:\s*(-?\d+)\s*\]$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static LyricsDoc Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new LyricsDoc(false, Array.Empty<LyricLine>());
        }

        var offset = 0;
        var lines = new List<LyricLine>();
        foreach (var rawLine in raw.Split(["\r\n", "\n"], StringSplitOptions.None))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var offsetMatch = OffsetHeader.Match(line);
            if (offsetMatch.Success)
            {
                if (int.TryParse(offsetMatch.Groups[1].Value, out var value))
                {
                    offset = value;
                }

                continue;
            }

            if (MetaLine.IsMatch(line))
            {
                continue;
            }

            var stamp = LineStamp.Match(line);
            if (!stamp.Success || !double.TryParse(stamp.Groups[1].Value, out var start))
            {
                continue;
            }

            var lineStart = start + offset;
            double? lineDuration = double.TryParse(stamp.Groups[2].Value, out var parsedLineDuration) && parsedLineDuration > 0
                ? parsedLineDuration
                : null;
            var rawBody = line[(stamp.Index + stamp.Length)..];
            var (body, translation) = LyricsParser.SplitInlineTranslation(rawBody);
            var segments = WordSegments(body, lineStart);
            var text = segments == null
                ? body.Trim()
                : string.Concat(segments.Select(segment => segment.Text)).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            lines.Add(new LyricLine(lineStart, text, translation, segments, lineDuration));
        }

        if (lines.Count == 0)
        {
            return new LyricsDoc(false, Array.Empty<LyricLine>());
        }

        lines.Sort((a, b) => (a.TimeMs ?? 0).CompareTo(b.TimeMs ?? 0));
        return new LyricsDoc(true, MergeTranslations(lines));
    }

    private static List<LyricSegment>? WordSegments(string body, double lineStartMs)
    {
        var marks = WordMark.Matches(body);
        if (marks.Count == 0)
        {
            return null;
        }

        var segments = new List<LyricSegment>();
        var leading = body[..marks[0].Index].Trim();
        if (leading.Length > 0)
        {
            segments.Add(new LyricSegment(lineStartMs, leading));
        }

        for (var index = 0; index < marks.Count; index++)
        {
            var mark = marks[index];
            if (!double.TryParse(mark.Groups[1].Value, out var wordOffset))
            {
                continue;
            }

            double? wordDuration = double.TryParse(mark.Groups[2].Value, out var parsedWordDuration) && parsedWordDuration > 0
                ? parsedWordDuration
                : null;
            var start = mark.Index + mark.Length;
            var end = index + 1 < marks.Count ? marks[index + 1].Index : body.Length;
            var text = body[start..end];
            if (text.Length == 0)
            {
                continue;
            }

            segments.Add(new LyricSegment(lineStartMs + wordOffset, text, wordDuration));
        }

        return segments.Count > 0 ? segments : null;
    }

    private static IReadOnlyList<LyricLine> MergeTranslations(List<LyricLine> lines)
    {
        var merged = new List<LyricLine>();
        foreach (var line in lines)
        {
            var previous = merged.Count > 0 ? merged[^1] : null;
            if (previous != null && previous.TimeMs == line.TimeMs && line.Segments == null && previous.Translation == null)
            {
                if (line.Text.Length > 0 && line.Text != previous.Text)
                {
                    merged[^1] = previous with { Translation = line.Text };
                }

                continue;
            }

            merged.Add(line);
        }

        return merged;
    }
}
