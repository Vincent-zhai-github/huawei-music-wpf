using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class LyricResource
{
    public const int MaxBytes = 512 * 1024;

    public static string? WordByWordLyricAddressFrom(in JsonElement response)
    {
        var songInfo = Prop(response, "songInfo");
        var extra = ExtraOf(response);
        var songExtra = ExtraOf(songInfo);
        var candidates = new[]
        {
            Prop(ObjectOf(Prop(songInfo, "lyrics")), "wordByWordLyric"),
            Prop(ObjectOf(Prop(songExtra, "lyrics")), "wordByWordLyric"),
            Prop(ObjectOf(Prop(response, "lyrics")), "wordByWordLyric"),
            Prop(ObjectOf(Prop(extra, "lyrics")), "wordByWordLyric"),
        };
        return FirstSafeUrl(candidates);
    }

    public static string? LyricAddressFrom(in JsonElement response)
    {
        var songInfo = Prop(response, "songInfo");
        var extra = ExtraOf(response);
        var songExtra = ExtraOf(songInfo);
        var candidates = new[]
        {
            Prop(response, "lyricAddress"),
            Prop(response, "lyricAddres"),
            Prop(songInfo, "lyricAddress"),
            Prop(songInfo, "lyricAddres"),
            Prop(extra, "lyricAddress"),
            Prop(extra, "lyricAddres"),
            Prop(songExtra, "lyricAddress"),
            Prop(songExtra, "lyricAddres"),
            Prop(ObjectOf(Prop(songInfo, "lyrics")), "lyricAddress"),
            Prop(ObjectOf(Prop(songInfo, "lyrics")), "lineByLineLyric"),
            Prop(ObjectOf(Prop(songExtra, "lyrics")), "lyricAddress"),
            Prop(ObjectOf(Prop(songExtra, "lyrics")), "lineByLineLyric"),
            Prop(ObjectOf(Prop(extra, "lyrics")), "lyricAddress"),
            Prop(ObjectOf(Prop(extra, "lyrics")), "lineByLineLyric"),
            Prop(ObjectOf(Prop(response, "lyrics")), "lyricAddress"),
            Prop(ObjectOf(Prop(response, "lyrics")), "lineByLineLyric"),
        };
        return FirstSafeUrl(candidates);
    }

    public static string? InlineLyricsFrom(in JsonElement response)
    {
        var songInfo = Prop(response, "songInfo");
        var extra = ExtraOf(response);
        var songExtra = ExtraOf(songInfo);
        var candidates = new[]
        {
            Prop(extra, "lyrics"),
            Prop(extra, "Lyrics"),
            Prop(songExtra, "lyrics"),
            Prop(songExtra, "Lyrics"),
            Prop(songInfo, "lyrics"),
            Prop(songInfo, "Lyrics"),
            Prop(response, "lyrics"),
            Prop(response, "Lyrics"),
        };
        foreach (var value in candidates)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = UnwrapLyricValue(value.GetString());
            if (text != null)
            {
                return text;
            }
        }

        return null;
    }

    public static async Task<string> ReadBoundedTextAsync(HttpResponseMessage response, int maxBytes = MaxBytes)
    {
        var declared = response.Content.Headers.ContentLength;
        if (declared.HasValue && declared.Value > maxBytes)
        {
            response.Dispose();
            throw new InvalidOperationException("歌词资源过大");
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            using var output = new MemoryStream();
            int read;
            while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (output.Length + read > maxBytes)
                {
                    throw new InvalidOperationException("歌词资源过大");
                }

                output.Write(buffer, 0, read);
            }

            return Encoding.UTF8.GetString(output.ToArray());
        }
        finally
        {
            response.Dispose();
        }
    }

    private static string? FirstSafeUrl(ReadOnlySpan<JsonElement> candidates)
    {
        foreach (var value in candidates)
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var text = value.GetString();
            if (text != null && SafeMediaUrl.IsSafeResourceUrl(text))
            {
                return text;
            }
        }

        return null;
    }

    private static JsonElement ExtraOf(in JsonElement response)
    {
        return ObjectOf(Prop(response, "contentExInfo"));
    }

    private static JsonElement ObjectOf(in JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            return element;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return default;
        }

        var raw = element.GetString();
        if (string.IsNullOrWhiteSpace(raw) || !raw.TrimStart().StartsWith('{'))
        {
            return default;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.Clone()
                : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static string? UnwrapLyricValue(string? value, int depth = 0)
    {
        if (value == null || depth > 2)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length == 0 || text.Length > MaxBytes)
        {
            return null;
        }

        if (!text.StartsWith('{'))
        {
            return text;
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            foreach (var name in new[] { "lyric", "lyrics", "content", "lrc" })
            {
                var element = Prop(root, name);
                if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                {
                    continue;
                }

                return element.ValueKind == JsonValueKind.String
                    ? UnwrapLyricValue(element.GetString(), depth + 1)
                    : null;
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement Prop(in JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value)
            ? value
            : default;
    }
}
