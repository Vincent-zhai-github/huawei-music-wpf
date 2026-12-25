using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core;

public static class LyricResource
{
    public const int MaxBytes = 512 * 1024;

    public static string? LyricAddressFrom(in JsonElement response)
    {
        var extra = ExtraOf(response);
        var candidates = new[]
        {
            Prop(response, "lyricAddress"),
            Prop(response, "lyricAddres"),
            Prop(extra, "lyricAddress"),
            Prop(extra, "lyricAddres"),
            Prop(Prop(extra, "lyrics"), "lyricAddress"),
            Prop(Prop(extra, "lyrics"), "lineByLineLyric"),
            Prop(Prop(response, "lyrics"), "lineByLineLyric"),
        };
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

    public static string? InlineLyricsFrom(in JsonElement response)
    {
        var extra = ExtraOf(response);
        var candidates = new[]
        {
            Prop(extra, "lyrics"),
            Prop(extra, "Lyrics"),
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

    private static JsonElement ExtraOf(in JsonElement response)
    {
        var element = Prop(response, "contentExInfo");
        if (element.ValueKind != JsonValueKind.String)
        {
            return element;
        }

        try
        {
            using var document = JsonDocument.Parse(element.GetString() ?? string.Empty);
            return document.RootElement.Clone();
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
