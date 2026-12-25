namespace HuaweiMusic.Core;

public static class DownloadPathPolicy
{
    private const int MaxNameLength = 80;
    private const int MaxExtensionLength = 8;

    private static readonly char[] InvalidChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly Dictionary<string, string> ContentExtensions = new(StringComparer.Ordinal)
    {
        ["mpeg"] = "mp3",
        ["mp3"] = "mp3",
        ["mp4"] = "m4a",
        ["m4a"] = "m4a",
        ["aac"] = "aac",
        ["flac"] = "flac",
        ["x-flac"] = "flac",
        ["ogg"] = "ogg",
        ["wav"] = "wav",
        ["x-wav"] = "wav",
        ["x-ms-wma"] = "wma",
        ["ape"] = "ape",
    };

    public static string SanitizeName(string? value, string fallback)
    {
        var cleaned = StripInvalid(value);
        if (cleaned.Length == 0)
        {
            cleaned = StripInvalid(fallback);
        }

        if (cleaned.Length > MaxNameLength)
        {
            cleaned = cleaned[..MaxNameLength];
        }

        cleaned = cleaned.TrimEnd(' ', '.');
        if (cleaned.Length == 0 || ReservedNames.Contains(cleaned.ToUpperInvariant()))
        {
            return "_" + (cleaned.Length == 0 ? "file" : cleaned);
        }

        return cleaned;
    }

    public static string ExtensionFor(string? format, string? contentType)
    {
        var fromFormat = NormalizeExtension(format);
        if (fromFormat != null)
        {
            return "." + fromFormat;
        }

        if (contentType != null)
        {
            var mediaType = contentType.Split(';', 2)[0].Trim().ToLowerInvariant();
            var separator = mediaType.IndexOf('/');
            if (separator >= 0 && separator + 1 < mediaType.Length)
            {
                var subtype = mediaType[(separator + 1)..];
                if (ContentExtensions.TryGetValue(subtype, out var mapped))
                {
                    return "." + mapped;
                }

                var normalized = NormalizeExtension(subtype);
                if (normalized != null)
                {
                    return "." + normalized;
                }
            }
        }

        return ".mp3";
    }

    public static string BuildFileName(
        string title, IReadOnlyList<ArtistRef> artists, string? format, string? contentType)
    {
        var artist = artists.Count > 0 ? SanitizeName(artists[0].Name, "未知艺人") : "未知艺人";
        var song = SanitizeName(title, "未知标题");
        return $"{artist} - {song}{ExtensionFor(format, contentType)}";
    }

    public static string ResolveTargetPath(string directory, string fileName)
    {
        Directory.CreateDirectory(directory);
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate))
        {
            return candidate;
        }

        var extension = Path.GetExtension(fileName);
        var stem = fileName[..^extension.Length];
        for (var index = 2; index < 1000; index++)
        {
            candidate = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(directory, $"{stem} ({Guid.NewGuid():N}){extension}");
    }

    private static string StripInvalid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var text = value.Trim();
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (Array.IndexOf(InvalidChars, character) >= 0 || character < ' ')
            {
                continue;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static string? NormalizeExtension(string? value)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0
            || text.Contains('/')
            || text.Contains('\\')
            || text.Contains("..", StringComparison.Ordinal))
        {
            return null;
        }

        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
        }

        var cleaned = builder.ToString();
        if (cleaned.Length == 0 || cleaned.Length > MaxExtensionLength)
        {
            return null;
        }

        return cleaned;
    }
}
