using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public static class ThemeController
{
    private static readonly Regex Rgba = new(@"rgba\((\d+),\s*(\d+),\s*(\d+),\s*([0-9.]+)\)", RegexOptions.Compiled);

    private static readonly Uri LightDictionary =
        new("pack://application:,,,/HuaweiMusic.Wpf;component/Themes/Light.xaml", UriKind.Absolute);

    private static readonly Uri DarkDictionary =
        new("pack://application:,,,/HuaweiMusic.Wpf;component/Themes/Dark.xaml", UriKind.Absolute);

    public static void Apply(AppSettings settings)
    {
        var resources = Application.Current.Resources;
        var appearance = settings.Appearance;
        var mode = ResolveMode(appearance.Theme);
        EnsureThemeDictionary(mode);
        var accentName = appearance.Accent == AccentName.Custom
            ? null
            : appearance.Accent.ToString().ToLowerInvariant();
        var palette = ThemePalette.ResolvePalette(accentName, appearance.CustomAccent, mode);
        resources["AccentBrush"] = SolidColorBrush(palette.Accent);
        resources["AccentLightBrush"] = SolidColorBrush(palette.Light);
        resources["AccentDeepBrush"] = SolidColorBrush(palette.Deep);
        resources["AccentSoftBrush"] = RgbaBrush(palette.Soft);
        resources["AccentLineBrush"] = RgbaBrush(palette.Line);
        resources["AccentShadowBrush"] = RgbaBrush(palette.Shadow);
        ApplySurfaces(resources, appearance, mode);
        var radius = Math.Max(0, appearance.CornerRadius);
        resources["RadiusUnit"] = new CornerRadius(radius);
        resources["RadiusSm"] = new CornerRadius(radius * 0.73);
        resources["RadiusMd"] = new CornerRadius(radius);
        resources["RadiusLg"] = new CornerRadius(radius * 1.45);
        resources["RadiusSM"] = new CornerRadius(radius * 0.73);
        resources["RadiusMD"] = new CornerRadius(radius);
        resources["RadiusLG"] = new CornerRadius(radius * 1.45);
        resources["RadiusXL"] = new CornerRadius(radius * 1.82);
        resources["RadiusStageCover"] = new CornerRadius(radius * 1.55);
        resources["AppFontSize"] = 13 * Math.Clamp(appearance.FontScale, 0.85, 1.2);
        resources["AppFontFamily"] = FontFamilyFor(appearance.FontFamily, appearance.CustomFont);
    }

    public static ThemeMode ResolveMode(ThemeMode mode)
    {
        if (mode != ThemeMode.System)
        {
            return mode;
        }

        try
        {
            var value = Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                1);
            return value is int light && light == 0 ? ThemeMode.Dark : ThemeMode.Light;
        }
        catch
        {
            return ThemeMode.Light;
        }
    }

    private static void EnsureThemeDictionary(ThemeMode mode)
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        var wantDark = mode == ThemeMode.Dark;
        var found = false;
        for (var i = merged.Count - 1; i >= 0; i--)
        {
            var isDark = ThemeNameOf(merged[i]);
            if (isDark == null)
            {
                continue;
            }

            if (isDark == wantDark)
            {
                found = true;
            }
            else
            {
                merged.RemoveAt(i);
            }
        }

        if (found)
        {
            return;
        }

        merged.Insert(Math.Min(1, merged.Count), new ResourceDictionary
        {
            Source = wantDark ? DarkDictionary : LightDictionary,
        });
    }

    private static bool? ThemeNameOf(ResourceDictionary dictionary)
    {
        var source = dictionary.Source?.OriginalString;
        if (string.IsNullOrEmpty(source))
        {
            return null;
        }

        if (source.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return source.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase) ? false : null;
    }

    private static void ApplySurfaces(
        ResourceDictionary resources, AppearanceSettings appearance, ThemeMode mode)
    {
        var opacity = Math.Clamp(appearance.PanelOpacity, 0, 1);
        if (mode == ThemeMode.Dark)
        {
            var glass = 0.55 + (Math.Clamp(opacity, 0.55, 1) - 0.55) / 0.45 * 0.17;
            resources["PanelBrush"] = Argb(glass, 0x1A, 0x1D, 0x22);
            resources["DockBrush"] = Argb(glass * 0.9, 0x1B, 0x1F, 0x25);
            resources["SidePanelBrush"] = Argb(glass * 0.97, 0x12, 0x14, 0x18);
            return;
        }

        resources["PanelBrush"] = Argb(opacity, 255, 255, 255);
        resources["DockBrush"] = Argb(opacity * 0.82, 255, 255, 255);
        resources["SidePanelBrush"] = Argb(opacity * 0.97, 252, 252, 250);
    }

    private static SolidColorBrush Argb(double alpha, byte r, byte g, byte b)
    {
        return Frozen(new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), r, g, b)));
    }

    private static SolidColorBrush SolidColorBrush(string hex)
    {
        var rgb = ThemePalette.HexToRgb(hex);
        var r = (byte)(rgb != null ? rgb[0] : 200);
        var g = (byte)(rgb != null ? rgb[1] : 32);
        var b = (byte)(rgb != null ? rgb[2] : 46);
        return Frozen(new SolidColorBrush(Color.FromRgb(r, g, b)));
    }

    private static SolidColorBrush RgbaBrush(string rgba)
    {
        var match = Rgba.Match(rgba ?? string.Empty);
        if (!match.Success)
        {
            return Frozen(new SolidColorBrush(Colors.Transparent));
        }

        var color = Color.FromArgb(
            (byte)Math.Round(double.Parse(match.Groups[4].Value, CultureInfo.InvariantCulture) * 255),
            byte.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
            byte.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture),
            byte.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        return Frozen(new SolidColorBrush(color));
    }

    private static FontFamily FontFamilyFor(FontChoice choice, string customFont)
    {
        var key = choice switch
        {
            FontChoice.Serif => "serif",
            FontChoice.Mono => "mono",
            _ => "sans",
        };
        var stack = choice == FontChoice.Custom && customFont.Trim().Length > 0
            ? ThemePalette.FontStackFor(customFont, ThemePalette.FontStacks["sans"])
            : ThemePalette.FontStacks[key];
        var families = stack.Split(',')
            .Select(part => part.Trim().Trim('"', '\''))
            .Where(part => part.Length > 0 && !IsGeneric(part))
            .Distinct()
            .ToList();
        return families.Count > 0 ? new FontFamily(string.Join(", ", families)) : new FontFamily();
    }

    private static bool IsGeneric(string family)
    {
        return family is "sans-serif" or "serif" or "monospace" or "ui-monospace" or "cursive" or "fantasy"
            or "Arial" or "Georgia";
    }

    private static SolidColorBrush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
