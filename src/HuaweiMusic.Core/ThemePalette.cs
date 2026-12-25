using System.Globalization;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public sealed record AccentPalette(
    string Accent,
    string Light,
    string Deep,
    string Soft,
    string Line,
    string Shadow);

public static class ThemePalette
{
    public static readonly IReadOnlyDictionary<string, AccentPalette> Accents =
        new Dictionary<string, AccentPalette>(StringComparer.Ordinal)
        {
            ["red"] = new AccentPalette(
                "#c8202e", "#e0364a", "#a51724",
                "rgba(200, 32, 46, 0.09)", "rgba(200, 32, 46, 0.28)", "rgba(200, 32, 46, 0.28)"),
            ["blue"] = new AccentPalette(
                "#2563eb", "#3b82f6", "#1d4ed8",
                "rgba(37, 99, 235, 0.10)", "rgba(37, 99, 235, 0.30)", "rgba(37, 99, 235, 0.26)"),
            ["green"] = new AccentPalette(
                "#15803d", "#22a05a", "#166534",
                "rgba(21, 128, 61, 0.10)", "rgba(21, 128, 61, 0.28)", "rgba(21, 128, 61, 0.24)"),
            ["amber"] = new AccentPalette(
                "#b45309", "#d97706", "#92400e",
                "rgba(180, 83, 9, 0.11)", "rgba(180, 83, 9, 0.30)", "rgba(180, 83, 9, 0.24)"),
            ["violet"] = new AccentPalette(
                "#6d28d9", "#8b5cf6", "#5b21b6",
                "rgba(109, 40, 217, 0.10)", "rgba(109, 40, 217, 0.28)", "rgba(109, 40, 217, 0.24)"),
        };

    public static readonly IReadOnlyDictionary<string, AccentPalette> DarkAccents =
        new Dictionary<string, AccentPalette>(StringComparer.Ordinal)
        {
            ["red"] = new AccentPalette(
                "#e23a4c", "#ff5b6b", "#ff6e7c",
                "rgba(226, 58, 76, 0.14)", "rgba(226, 58, 76, 0.42)", "rgba(226, 58, 76, 0.34)"),
            ["blue"] = new AccentPalette(
                "#4d8dff", "#74a8ff", "#7db4ff",
                "rgba(77, 141, 255, 0.16)", "rgba(77, 141, 255, 0.42)", "rgba(77, 141, 255, 0.34)"),
            ["green"] = new AccentPalette(
                "#34c26b", "#57d98a", "#63e196",
                "rgba(52, 194, 107, 0.16)", "rgba(52, 194, 107, 0.42)", "rgba(52, 194, 107, 0.34)"),
            ["amber"] = new AccentPalette(
                "#e0912f", "#f2ac55", "#f7bc72",
                "rgba(224, 145, 47, 0.16)", "rgba(224, 145, 47, 0.42)", "rgba(224, 145, 47, 0.34)"),
            ["violet"] = new AccentPalette(
                "#a46bff", "#bc90ff", "#c9a3ff",
                "rgba(164, 107, 255, 0.16)", "rgba(164, 107, 255, 0.42)", "rgba(164, 107, 255, 0.34)"),
        };

    public static readonly IReadOnlyDictionary<string, string> FontStacks =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sans"] = "'Inter', 'Noto Sans CJK SC', 'Noto Sans SC', 'Source Han Sans SC', 'PingFang SC', 'Hiragino Sans GB', 'Microsoft YaHei', 'Segoe UI', Arial, sans-serif",
            ["serif"] = "'Noto Serif CJK SC', 'Noto Serif SC', 'Source Han Serif SC', 'AR PL UMing CN', 'Songti SC', STSong, SimSun, Georgia, serif",
            ["mono"] = "ui-monospace, 'JetBrains Mono', 'Noto Sans Mono CJK SC', 'Sarasa Mono SC', Consolas, monospace",
        };

    private static readonly Regex HexPattern = new(@"^#?([0-9a-f]{6})$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex FontNoise = new(@"[""'\\;{}<>]", RegexOptions.Compiled);

    public static int[]? HexToRgb(string? hex)
    {
        var match = HexPattern.Match((hex ?? string.Empty).Trim());
        if (!match.Success)
        {
            return null;
        }

        var value = int.Parse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return [(value >> 16) & 255, (value >> 8) & 255, value & 255];
    }

    public static (double Hue, double Saturation, double Lightness) RgbToHsl(int r, int g, int b)
    {
        double red = r / 255.0;
        double green = g / 255.0;
        double blue = b / 255.0;
        var max = Math.Max(red, Math.Max(green, blue));
        var min = Math.Min(red, Math.Min(green, blue));
        var lightness = (max + min) / 2;
        if (max == min)
        {
            return (0, 0, lightness * 100);
        }

        var delta = max - min;
        var saturation = lightness > 0.5 ? delta / (2 - max - min) : delta / (max + min);
        double hue;
        if (max == red)
        {
            hue = (green - blue) / delta + (green < blue ? 6 : 0);
        }
        else if (max == green)
        {
            hue = (blue - red) / delta + 2;
        }
        else
        {
            hue = (red - green) / delta + 4;
        }

        return (hue * 60, saturation * 100, lightness * 100);
    }

    public static string HslToHex(double hue, double saturation, double lightness)
    {
        var h = (((hue % 360) + 360) % 360) / 360;
        var s = Math.Min(100, Math.Max(0, saturation)) / 100;
        var l = Math.Min(100, Math.Max(0, lightness)) / 100;
        if (s == 0)
        {
            var gray = (int)Math.Round(l * 255);
            return $"#{gray:x2}{gray:x2}{gray:x2}";
        }

        var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        var p = 2 * l - q;
        var r = Channel(p, q, h + 1.0 / 3);
        var g = Channel(p, q, h);
        var b = Channel(p, q, h - 1.0 / 3);
        return $"#{r:x2}{g:x2}{b:x2}";
    }

    public static AccentPalette TintFromHex(string? hex)
    {
        var rgb = HexToRgb(hex);
        var baseColor = rgb ?? [200, 32, 46];
        var normalized = rgb != null
            ? $"#{baseColor[0]:x2}{baseColor[1]:x2}{baseColor[2]:x2}"
            : "#c8202e";
        var (hue, saturation, lightness) = RgbToHsl(baseColor[0], baseColor[1], baseColor[2]);
        return new AccentPalette(
            normalized,
            HslToHex(hue, saturation + 6, Math.Min(92, lightness + 12)),
            HslToHex(hue, Math.Min(100, saturation + 4), Math.Max(12, lightness - 14)),
            $"rgba({baseColor[0]}, {baseColor[1]}, {baseColor[2]}, 0.10)",
            $"rgba({baseColor[0]}, {baseColor[1]}, {baseColor[2]}, 0.30)",
            $"rgba({baseColor[0]}, {baseColor[1]}, {baseColor[2]}, 0.26)");
    }

    public static AccentPalette ResolvePalette(
        string? accentName, string? customHex, ThemeMode mode = ThemeMode.Light)
    {
        if (mode == ThemeMode.Dark)
        {
            if (accentName != null && DarkAccents.TryGetValue(accentName, out var darkPalette))
            {
                return darkPalette;
            }

            return TintFromHexForDark(customHex);
        }

        if (accentName != null && Accents.TryGetValue(accentName, out var palette))
        {
            return palette;
        }

        return TintFromHex(customHex);
    }

    public static AccentPalette TintFromHexForDark(string? hex)
    {
        var rgb = HexToRgb(hex) ?? [200, 32, 46];
        var (hue, saturation, lightness) = RgbToHsl(rgb[0], rgb[1], rgb[2]);
        var darkSaturation = Math.Max(saturation, 52);
        var darkLightness = Math.Min(72, Math.Max(58, lightness));
        var accent = HslToHex(hue, darkSaturation, darkLightness);
        var accentRgb = HexToRgb(accent) ?? [226, 58, 76];
        return new AccentPalette(
            accent,
            HslToHex(hue, Math.Min(100, darkSaturation + 6), Math.Min(88, darkLightness + 10)),
            HslToHex(hue, darkSaturation, Math.Min(90, darkLightness + 16)),
            $"rgba({accentRgb[0]}, {accentRgb[1]}, {accentRgb[2]}, 0.16)",
            $"rgba({accentRgb[0]}, {accentRgb[1]}, {accentRgb[2]}, 0.42)",
            $"rgba({accentRgb[0]}, {accentRgb[1]}, {accentRgb[2]}, 0.34)");
    }

    public static string FontStackFor(string? family, string fallback)
    {
        var cleaned = FontNoise.Replace(family ?? string.Empty, string.Empty).Trim();
        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80];
        }

        return cleaned.Length == 0 ? fallback : $"\"{cleaned}\", {fallback}";
    }

    private static int Channel(double p, double q, double t)
    {
        var value = t;
        if (value < 0)
        {
            value += 1;
        }

        if (value > 1)
        {
            value -= 1;
        }

        double result;
        if (value < 1.0 / 6)
        {
            result = p + (q - p) * 6 * value;
        }
        else if (value < 1.0 / 2)
        {
            result = q;
        }
        else if (value < 2.0 / 3)
        {
            result = p + (q - p) * (2.0 / 3 - value) * 6;
        }
        else
        {
            result = p;
        }

        return (int)Math.Round(Math.Min(1, Math.Max(0, result)) * 255);
    }
}
