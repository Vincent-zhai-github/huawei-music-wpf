using System.Net.Http;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class LyricsFallback
{
    public const string UserAgent = "HuaweiMusicDesktop/0.0.1 (unofficial study client)";
    public const long MaxBytes = 512 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public static async Task<LyricsDoc?> ThirdPartyLyricsAsync(HttpClient client, LyricsQuery query)
    {
        if (string.IsNullOrWhiteSpace(query.Title))
        {
            return null;
        }

        foreach (var provider in new Func<HttpClient, LyricsQuery, Task<LyricsDoc?>>[] { FromKugouAsync, FromLrclibAsync })
        {
            try
            {
                var doc = await provider(client, query).ConfigureAwait(false);
                if (doc != null)
                {
                    return doc;
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static async Task<LyricsDoc?> FromKugouAsync(HttpClient client, LyricsQuery query)
    {
        var headers = new Dictionary<string, string> { ["referer"] = "https://www.kugou.com/" };
        var search = await ReadJsonAsync(client, LyricsProvider.KugouSearchUrl(query), headers).ConfigureAwait(false);
        var candidates = search == null ? Array.Empty<LyricCandidate>() : LyricsProvider.KugouCandidates(search.Value);
        var match = LyricsProvider.PickCandidate(candidates, query);
        if (match?.Candidate.Hash is not { Length: > 0 } hash)
        {
            return null;
        }

        var index = await ReadJsonAsync(client, LyricsProvider.KugouLyricSearchUrl(hash), headers).ConfigureAwait(false);
        var lyrics = index == null ? Array.Empty<LyricCandidate>() : LyricsProvider.KugouCandidatesById(index.Value);
        var pick = LyricsProvider.PickCandidate(lyrics, query);
        var candidate = pick?.Candidate ?? (lyrics.Count > 0 ? lyrics[0] : null);
        if (candidate == null)
        {
            return null;
        }

        var downloaded = await ReadJsonAsync(
            client,
            LyricsProvider.KugouDownloadUrl(candidate.Id, candidate.AccessKey, "krc"),
            headers).ConfigureAwait(false);
        var doc = downloaded == null ? null : ParseKugouPayload(downloaded.Value);
        if (doc == null)
        {
            var lrc = await ReadJsonAsync(
                client,
                LyricsProvider.KugouDownloadUrl(candidate.Id, candidate.AccessKey),
                headers).ConfigureAwait(false);
            var text = lrc == null ? null : LyricsProvider.DecodeKugouLyrics(lrc.Value);
            doc = text == null ? null : LyricsParser.Parse(text);
        }

        if (doc == null || doc.Lines.Count == 0)
        {
            return null;
        }

        return doc with
        {
            Source = "kugou",
            MatchedTitle = match.Candidate.Title,
            MatchedArtist = string.Join(" / ", match.Candidate.Artists),
        };
    }

    private static LyricsDoc? ParseKugouPayload(in JsonElement payload)
    {
        var bytes = LyricsProvider.KugouContentBytes(payload);
        if (bytes == null || bytes.Length == 0)
        {
            return null;
        }

        if (KrcDecoder.LooksLikeKrc(bytes))
        {
            var krc = KrcDecoder.Decode(bytes);
            var parsedKrc = krc == null ? null : KrcParser.Parse(krc);
            return parsedKrc is { Lines.Count: > 0 } ? parsedKrc : null;
        }

        var text = System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF').Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var parsed = LyricsParser.Parse(text);
        return parsed.Lines.Count > 0 ? parsed : null;
    }

    private static async Task<LyricsDoc?> FromLrclibAsync(HttpClient client, LyricsQuery query)
    {
        var search = await ReadJsonAsync(client, LyricsProvider.LrclibSearchUrl(query)).ConfigureAwait(false);
        var candidates = search == null ? Array.Empty<LyricCandidate>() : LyricsProvider.LrclibCandidates(search.Value);
        var match = LyricsProvider.PickCandidate(candidates, query);
        if (match == null)
        {
            return null;
        }

        var text = match.Candidate.SyncedLyrics ?? match.Candidate.PlainLyrics;
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var doc = LyricsParser.Parse(text);
        if (doc.Lines.Count == 0)
        {
            return null;
        }

        return doc with
        {
            Source = "lrclib",
            MatchedTitle = match.Candidate.Title,
            MatchedArtist = string.Join(" / ", match.Candidate.Artists),
        };
    }

    private static async Task<JsonElement?> ReadJsonAsync(
        HttpClient client, string url, IReadOnlyDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("accept", "application/json,text/plain,*/*");
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (headers != null)
        {
            foreach (var header in headers)
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        using var timeout = new CancellationTokenSource(Timeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await client
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                return null;
            }

            var declared = response.Content.Headers.ContentLength;
            if (declared.HasValue && declared.Value > MaxBytes)
            {
                response.Dispose();
                return null;
            }

            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            response.Dispose();
            if (text.Length > MaxBytes)
            {
                return null;
            }

            try
            {
                using var document = JsonDocument.Parse(text);
                return document.RootElement.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            response?.Dispose();
            return null;
        }
    }
}
