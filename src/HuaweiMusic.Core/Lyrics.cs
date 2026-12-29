using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public sealed record LyricSegment(double? TimeMs, string Text, double? DurationMs = null);

public sealed record LyricLine(
    double? TimeMs,
    string Text,
    string? Translation = null,
    IReadOnlyList<LyricSegment>? Segments = null,
    double? DurationMs = null);

public readonly record struct LyricSweepProgress(
    int CompletedChars,
    int ActiveCharStart,
    int ActiveCharLength,
    double ActiveFraction);

public sealed record LyricsDoc(
    bool Synced,
    IReadOnlyList<LyricLine> Lines,
    string? Source = null,
    string? MatchedTitle = null,
    string? MatchedArtist = null);

public static class LyricsParser
{
    private static readonly Regex WordMark =
        new(@"<(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?>", RegexOptions.Compiled);

    private static readonly Regex Metadata =
        new(@"^\[(ti|ar|al|by|re|ve|length|offset)\s*:.*\]$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Stamp =
        new(@"\[(\d{1,3}):(\d{1,2})(?:[.:](\d{1,3}))?\]", RegexOptions.Compiled);

    private static readonly Regex OffsetHeader =
        new(@"^\[offset:\s*(-?\d+)\s*\]$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static LyricsDoc Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new LyricsDoc(false, Array.Empty<LyricLine>());
        }

        var offset = 0;
        var timed = new List<LyricLine>();
        var plain = new List<LyricLine>();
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
                if (double.TryParse(offsetMatch.Groups[1].Value, out var value))
                {
                    offset = (int)value;
                }

                continue;
            }

            if (Metadata.IsMatch(line))
            {
                continue;
            }

            var stamps = Stamp.Matches(line);
            if (stamps.Count == 0)
            {
                var segments = ParseWordSegments(line, offset);
                if (segments != null)
                {
                    plain.Add(new LyricLine(null, StripWordMarks(line).Trim(), null, segments));
                }
                else
                {
                    plain.Add(new LyricLine(null, line));
                }

                continue;
            }

            var last = stamps[^1];
            var rawBody = line[(last.Index + last.Length)..].Trim();
            var (body, translation) = SplitInlineTranslation(rawBody);
            var text = StripWordMarks(body).Trim();
            foreach (Match stamp in stamps)
            {
                var timeMs = StampToMs(stamp.Groups[1].Value, stamp.Groups[2].Value, stamp.Groups[3].Value, offset);
                if (timeMs == null)
                {
                    continue;
                }

                var segments = ParseWordSegments(body, offset, timeMs);
                timed.Add(new LyricLine(timeMs, text, translation, segments));
            }
        }

        if (timed.Count == 0)
        {
            return new LyricsDoc(false, plain);
        }

        timed.Sort((a, b) => (a.TimeMs ?? 0).CompareTo(b.TimeMs ?? 0));
        return new LyricsDoc(true, MergeTranslations(timed));
    }

    public static int ActiveIndex(IReadOnlyList<LyricLine> lines, double positionMs)
    {
        if (lines.Count == 0 || !double.IsFinite(positionMs))
        {
            return -1;
        }

        var index = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var time = lines[i].TimeMs;
            if (time == null)
            {
                continue;
            }

            if (time <= positionMs)
            {
                index = i;
            }
            else
            {
                break;
            }
        }

        return index;
    }

    public static int SungSegments(IReadOnlyList<LyricSegment>? segments, double positionMs)
    {
        if (segments == null || segments.Count == 0 || !double.IsFinite(positionMs))
        {
            return 0;
        }

        var count = 0;
        for (var index = 0; index < segments.Count; index++)
        {
            var time = segments[index].TimeMs;
            if (time is { } value && value > positionMs)
            {
                break;
            }

            count = index + 1;
        }

        return count;
    }

    public static LyricSweepProgress ComputeSweepProgress(
        IReadOnlyList<LyricSegment>? segments,
        double positionMs,
        double? lineEndMs = null)
    {
        if (segments == null || segments.Count == 0 || !double.IsFinite(positionMs))
        {
            return default;
        }

        var charOffset = 0;
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var length = segment.Text.Length;
            if (segment.TimeMs is not { } startMs)
            {
                charOffset += length;
                continue;
            }

            if (positionMs < startMs)
            {
                return new LyricSweepProgress(charOffset, charOffset, 0, 0);
            }

            double? nextStartMs = null;
            for (var next = index + 1; next < segments.Count; next++)
            {
                if (segments[next].TimeMs is { } candidate && candidate > startMs)
                {
                    nextStartMs = candidate;
                    break;
                }
            }

            double endMs;
            if (segment.DurationMs is { } durationMs && durationMs > 0)
            {
                endMs = startMs + durationMs;
                if (nextStartMs is { } ns && ns < endMs)
                {
                    endMs = ns;
                }
            }
            else if (nextStartMs is { } ns)
            {
                endMs = ns;
            }
            else if (lineEndMs is { } explicitEnd && explicitEnd > startMs)
            {
                endMs = explicitEnd;
            }
            else
            {
                endMs = startMs + Math.Max(300.0, length * 220.0);
            }

            if (endMs <= startMs || positionMs >= endMs)
            {
                charOffset += length;
                continue;
            }

            var fraction = Math.Clamp((positionMs - startMs) / (endMs - startMs), 0.0, 1.0);
            return new LyricSweepProgress(charOffset, charOffset, length, fraction);
        }

        return new LyricSweepProgress(charOffset, charOffset, 0, 0);
    }

    public static double? LineEndMs(IReadOnlyList<LyricLine> lines, int index)
    {
        if (index < 0 || index >= lines.Count)
        {
            return null;
        }

        var line = lines[index];
        if (line.TimeMs is { } start && line.DurationMs is { } duration && duration > 0)
        {
            return start + duration;
        }

        for (var next = index + 1; next < lines.Count; next++)
        {
            if (lines[next].TimeMs is { } nextTime && (line.TimeMs == null || nextTime > line.TimeMs.Value))
            {
                return nextTime;
            }
        }

        return null;
    }

    private static double? StampToMs(string minutesText, string secondsText, string fractionText, int offset)
    {
        if (!double.TryParse(minutesText, out var minutes) || !double.TryParse(secondsText, out var seconds) || seconds > 59)
        {
            return null;
        }

        var ms = double.Parse((fractionText ?? string.Empty).PadRight(3, '0') == string.Empty ? "000" : (fractionText ?? string.Empty).PadRight(3, '0'));
        return Math.Max(0, minutes * 60_000 + seconds * 1_000 + ms + offset);
    }

    private static List<LyricSegment>? ParseWordSegments(string body, int offset, double? fallbackTimeMs = null)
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
            segments.Add(new LyricSegment(fallbackTimeMs, leading));
        }

        for (var index = 0; index < marks.Count; index++)
        {
            var mark = marks[index];
            var start = mark.Index + mark.Length;
            var end = index + 1 < marks.Count ? marks[index + 1].Index : body.Length;
            var timeMs = StampToMs(mark.Groups[1].Value, mark.Groups[2].Value, mark.Groups[3].Value, offset);
            var text = body[start..end];
            if (timeMs == null || text.Length == 0)
            {
                continue;
            }

            segments.Add(new LyricSegment(timeMs, text));
        }

        return segments.Count > 0 ? segments : null;
    }

    internal static (string Body, string? Translation) SplitInlineTranslation(string body)
    {
        var caret = body.LastIndexOf('^');
        if (caret <= 0 || caret >= body.Length - 1)
        {
            return (body, null);
        }

        var left = body[..caret].TrimEnd();
        var right = body[(caret + 1)..].Trim();
        if (left.Length == 0 || right.Length == 0 || right.Contains('<'))
        {
            return (body, null);
        }

        return (left, right);
    }

    private static string StripWordMarks(string body)
    {
        return WordMark.Replace(body, string.Empty);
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
