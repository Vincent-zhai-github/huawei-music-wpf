using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public sealed record LyricsQuery(string? Title, string? Artist, string? Album, double? DurationSeconds);

public sealed record LyricCandidate(
    string Title,
    IReadOnlyList<string> Artists,
    double? DurationSeconds,
    string? Artist = null,
    string? Id = null,
    string? AccessKey = null,
    string? Hash = null,
    string? SyncedLyrics = null,
    string? PlainLyrics = null);

public sealed record ScoredCandidate(LyricCandidate Candidate, double Score);

public static class LyricsProvider
{
    public const double MinScore = 1.5;

    private static readonly Regex Brackets = new(@"[([【（][^)\]】）]*[)\]】）]", RegexOptions.Compiled);
    private static readonly Regex Noise = new(@"[\s\-_·・.,，。!！?？'""“”‘’:：/\\|、]", RegexOptions.Compiled);
    private static readonly Regex ArtistSplit = new(@"[、/&,;]| feat\.? | ft\.? ", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string NormalizeName(string? value)
    {
        var text = value ?? string.Empty;
        if (text.Length == 0)
        {
            return string.Empty;
        }

        return Noise.Replace(Brackets.Replace(text, string.Empty).ToLowerInvariant(), string.Empty);
    }

    public static double? ScoreCandidate(LyricCandidate? candidate, LyricsQuery? query)
    {
        var candidateTitle = NormalizeName(candidate?.Title);
        var wantedTitle = NormalizeName(query?.Title);
        if (candidateTitle.Length == 0 || wantedTitle.Length == 0)
        {
            return null;
        }

        var exactTitle = candidateTitle == wantedTitle;
        var looseTitle = candidateTitle.Contains(wantedTitle, StringComparison.Ordinal)
            || wantedTitle.Contains(candidateTitle, StringComparison.Ordinal);
        if (!exactTitle && !looseTitle)
        {
            return null;
        }

        var wantedArtists = SplitArtists(query?.Artist);
        var candidateArtists = candidate?.Artists != null
            ? candidate.Artists.Select(name => NormalizeName(name)).Where(name => name.Length > 0).ToList()
            : SplitArtists(candidate?.Artist);
        var artistExact = wantedArtists.Count > 0 && candidateArtists.Any(name => wantedArtists.Contains(name));
        var artistLoose = wantedArtists.Count > 0 && candidateArtists.Any(name => wantedArtists.Any(wanted =>
            name.Contains(wanted, StringComparison.Ordinal) || wanted.Contains(name, StringComparison.Ordinal)));
        if (wantedArtists.Count > 0 && !artistLoose)
        {
            return null;
        }

        var wantedDuration = query?.DurationSeconds ?? double.NaN;
        var candidateDuration = candidate?.DurationSeconds ?? double.NaN;
        var bothDurations = double.IsFinite(wantedDuration) && wantedDuration > 30
            && double.IsFinite(candidateDuration) && candidateDuration > 30;
        var delta = bothDurations ? Math.Abs(candidateDuration - wantedDuration) : (double?)null;
        var durationClose = delta != null && delta.Value <= 8;
        if (!exactTitle && !durationClose)
        {
            return null;
        }

        var score = exactTitle ? 1.3 : 0.9;
        if (artistExact)
        {
            score += 0.9;
        }
        else if (artistLoose)
        {
            score += 0.6;
        }

        if (delta != null)
        {
            if (delta.Value <= 3)
            {
                score += 0.6;
            }
            else if (delta.Value <= 8)
            {
                score += 0.3;
            }
            else if (delta.Value > 25)
            {
                score -= 0.5;
            }
        }

        return score;
    }

    public static ScoredCandidate? PickCandidate(IReadOnlyList<LyricCandidate>? candidates, LyricsQuery? query)
    {
        if (candidates == null)
        {
            return null;
        }

        ScoredCandidate? best = null;
        foreach (var candidate in candidates)
        {
            var score = ScoreCandidate(candidate, query);
            if (score == null || score.Value < MinScore)
            {
                continue;
            }

            if (best == null || score.Value > best.Score)
            {
                best = new ScoredCandidate(candidate, score.Value);
            }
        }

        return best;
    }

    public static string KugouSearchUrl(LyricsQuery? query)
    {
        var keyword = string.Join(' ', new[] { query?.Title, query?.Artist }
            .Where(text => !string.IsNullOrEmpty(text))).Trim();
        return $"https://songsearch.kugou.com/song_search_v2?{EncodeQuery(new (string, string)[] {
            ("keyword", keyword), ("page", "1"), ("pagesize", "20"), ("platform", "WebFilter"),
            ("userid", "0"), ("clientver", "2000"), ("iscorrection", "1"), ("privilege_filter", "0"), ("filter", "10"),
        })}";
    }

    public static IReadOnlyList<LyricCandidate> KugouCandidates(in JsonElement payload)
    {
        var rows = Prop(Prop(payload, "data"), "lists");
        if (rows.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricCandidate>();
        }

        var candidates = new List<LyricCandidate>();
        foreach (var row in rows.EnumerateArray())
        {
            var title = Prop(row, "SongName");
            var singer = Prop(row, "SingerName");
            var hash = Prop(row, "FileHash");
            if (title.ValueKind != JsonValueKind.String || hash.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var titleText = title.GetString() ?? string.Empty;
            var hashText = hash.GetString() ?? string.Empty;
            if (titleText.Length == 0 || hashText.Length == 0)
            {
                continue;
            }

            var artists = singer.ValueKind == JsonValueKind.String
                ? SplitList(singer.GetString())
                : Array.Empty<string>();
            var duration = NumberOrNull(Prop(row, "Duration"));
            candidates.Add(new LyricCandidate(titleText, artists, duration is > 0 ? duration : null, Hash: hashText));
        }

        return candidates;
    }

    public static string KugouLyricSearchUrl(string? hash)
    {
        return $"https://krcs.kugou.com/search?{EncodeQuery(new (string, string)[] {
            ("ver", "1"), ("man", "yes"), ("client", "mobi"), ("keyword", ""), ("duration", ""), ("hash", hash ?? ""),
        })}";
    }

    public static IReadOnlyList<LyricCandidate> KugouCandidatesById(in JsonElement payload)
    {
        var rows = Prop(payload, "candidates");
        if (rows.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricCandidate>();
        }

        var candidates = new List<LyricCandidate>();
        foreach (var row in rows.EnumerateArray())
        {
            var id = StringValue(Prop(row, "id"));
            var accessKey = StringValue(Prop(row, "accesskey"));
            var title = Prop(row, "song");
            var singer = Prop(row, "singer");
            if (id.Length == 0 || accessKey.Length == 0)
            {
                continue;
            }

            var artists = singer.ValueKind == JsonValueKind.String
                ? SplitList(singer.GetString())
                : Array.Empty<string>();
            var duration = NumberOrNull(Prop(row, "duration"));
            candidates.Add(new LyricCandidate(
                title.ValueKind == JsonValueKind.String ? title.GetString() ?? string.Empty : string.Empty,
                artists,
                duration is > 0 ? duration / 1000 : null,
                Id: id,
                AccessKey: accessKey));
        }

        return candidates;
    }

    public static string KugouDownloadUrl(string? id, string? accessKey, string format = "lrc")
    {
        return $"https://lyrics.kugou.com/download?{EncodeQuery(new (string, string)[] {
            ("ver", "1"), ("client", "pc"), ("id", id ?? ""), ("accesskey", accessKey ?? ""),
            ("fmt", format), ("charset", "utf8"),
        })}";
    }

    public static byte[]? KugouContentBytes(in JsonElement payload)
    {
        var content = Prop(payload, "content");
        if (content.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var encoded = content.GetString();
        if (string.IsNullOrEmpty(encoded))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(encoded);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string? DecodeKugouLyrics(in JsonElement payload)
    {
        var bytes = KugouContentBytes(payload);
        if (bytes == null)
        {
            return null;
        }

        var text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        return text.Trim().Length > 0 ? text : null;
    }

    public static string LrclibSearchUrl(LyricsQuery? query)
    {
        var q = string.Join(' ', new[] { query?.Title, query?.Artist }
            .Where(text => !string.IsNullOrEmpty(text))).Trim();
        return $"https://lrclib.net/api/search?{EncodeQuery(new (string, string)[] { ("q", q) })}";
    }

    public static IReadOnlyList<LyricCandidate> LrclibCandidates(in JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<LyricCandidate>();
        }

        var candidates = new List<LyricCandidate>();
        foreach (var row in payload.EnumerateArray())
        {
            var title = Prop(row, "trackName");
            if (title.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var titleText = title.GetString() ?? string.Empty;
            if (titleText.Length == 0 || Prop(row, "instrumental").ValueKind == JsonValueKind.True)
            {
                continue;
            }

            var artistName = Prop(row, "artistName");
            var artists = artistName.ValueKind == JsonValueKind.String
                ? SplitList(artistName.GetString())
                : Array.Empty<string>();
            var duration = NumberOrNull(Prop(row, "duration"));
            var synced = TextOrNull(Prop(row, "syncedLyrics"));
            var plain = TextOrNull(Prop(row, "plainLyrics"));
            if (string.IsNullOrEmpty(synced) && string.IsNullOrEmpty(plain))
            {
                continue;
            }

            candidates.Add(new LyricCandidate(
                titleText, artists, duration is > 0 ? duration : null, SyncedLyrics: synced, PlainLyrics: plain));
        }

        return candidates;
    }

    private static IReadOnlyList<string> SplitArtists(string? value)
    {
        var names = new List<string>();
        foreach (var part in ArtistSplit.Split(value ?? string.Empty))
        {
            var name = NormalizeName(part);
            if (name.Length > 0)
            {
                names.Add(name);
            }
        }

        return names;
    }

    private static IReadOnlyList<string> SplitList(string? value)
    {
        if (value == null)
        {
            return Array.Empty<string>();
        }

        return value.Split(['、', '/', '&', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(part => part.Length > 0)
            .ToArray();
    }

    private static string EncodeQuery((string Key, string Value)[] parameters)
    {
        return string.Join("&", parameters.Select(parameter =>
            $"{WebUtility.UrlEncode(parameter.Key)}={WebUtility.UrlEncode(parameter.Value)}"));
    }

    private static JsonElement Prop(in JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value
            : default;
    }

    private static double? NumberOrNull(in JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            var value = element.GetDouble();
            if (double.IsFinite(value))
            {
                return value;
            }
        }

        return null;
    }

    private static string StringValue(in JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => string.Empty,
        };
    }

    private static string? TextOrNull(in JsonElement element)
    {
        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }
}
