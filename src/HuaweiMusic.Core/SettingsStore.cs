using System.Text.Json;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core;

public enum CloseBehavior
{
    Quit,
    Tray,
}

public enum AccentName
{
    Red,
    Blue,
    Green,
    Amber,
    Violet,
    Custom,
}

public enum FontChoice
{
    Sans,
    Serif,
    Mono,
    Custom,
}

public enum ThemeMode
{
    Light,
    Dark,
    System,
}

public enum LyricsAlignment
{
    Left,
    Center,
}

public sealed record AppearanceSettings(
    AccentName Accent,
    double PanelOpacity,
    double CornerRadius,
    double FontScale,
    FontChoice FontFamily,
    string CustomAccent,
    string CustomFont,
    ThemeMode Theme);

public sealed record LyricPosition(int X, int Y);

public sealed record DesktopLyricsSettings(
    bool Enabled,
    bool Locked,
    LyricPosition? Position,
    string FontColor,
    double BackgroundOpacity);

public enum TaskbarPlayerSide
{
    Left,
    Right,
}

public sealed record TaskbarPlayerSettings(
    string BackgroundColor,
    double BackgroundOpacity,
    string FontColor,
    string IconColor,
    TaskbarPlayerSide Side,
    bool ShowLyrics,
    double CardWidth)
{
    public const double MinCardWidth = 136;
    public const double DefaultCardWidth = 320;
    public const double MaxCardWidth = 720;
}

public sealed record DownloadSettings(string Directory, Quality? Quality)
{
    public static string DefaultDirectory()
    {
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (string.IsNullOrWhiteSpace(music))
        {
            music = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        }

        return Path.Combine(music, "华为音乐");
    }
}

public sealed record AudioOutputSettings(string DeviceId, string DeviceName)
{
    public const int MaxDeviceIdLength = 200;
    public const int MaxDeviceNameLength = 100;
}

public sealed record UpdateSettings(bool AutoCheckOnStartup, string CustomFeedUrl);

public sealed record AppSettings(
    CloseBehavior CloseBehavior,
    Quality Quality,
    double Volume,
    RepeatMode RepeatMode,
    bool Shuffle,
    bool SyncHistory,
    bool ThirdPartyLyrics,
    bool TaskbarMediaControls,
    AppearanceSettings Appearance,
    ShortcutsSettings Shortcuts,
    DesktopLyricsSettings DesktopLyrics,
    TaskbarPlayerSettings TaskbarPlayer,
    DownloadSettings Download,
    AudioOutputSettings AudioOutput,
    bool LaunchOnStartup,
    UpdateSettings Update,
    string DailyRecommendClientVersion = MusicClient.DailyRecommendVersion12,
    LyricsAlignment ListenNowLyricsAlignment = LyricsAlignment.Left);

public static class SettingsStore
{
    private static readonly Regex HexColor = new(@"^#[0-9a-f]{6}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static AppSettings Defaults { get; } = new(
        CloseBehavior.Quit,
        Quality.Standard,
        0.85,
        RepeatMode.Off,
        false,
        true,
        true,
        true,
        new AppearanceSettings(AccentName.Red, 1, 11, 1, FontChoice.Sans, "#c8202e", string.Empty, ThemeMode.Light),
        Shortcuts.DefaultShortcuts,
        new DesktopLyricsSettings(false, false, null, "#ffffff", 0.55),
        new TaskbarPlayerSettings(
            "#1b1d21", 0.94, "#ffffff", "#ffffff", TaskbarPlayerSide.Right, true,
            TaskbarPlayerSettings.DefaultCardWidth),
        new DownloadSettings(DownloadSettings.DefaultDirectory(), null),
        new AudioOutputSettings("", ""),
        false,
        new UpdateSettings(true, string.Empty));

    public static async Task<AppSettings> LoadAsync(string directory)
    {
        var stored = await JsonStore.LoadAsync<JsonElement?>(directory, "settings", null).ConfigureAwait(false);
        return Sanitize(stored, Defaults);
    }

    public static Task SaveAsync(string directory, AppSettings settings)
    {
        var sanitized = Sanitize(JsonSerializer.SerializeToElement(settings, CoreJson.Options), settings);
        return JsonStore.SaveAsync(directory, "settings", JsonSerializer.SerializeToElement(sanitized, CoreJson.Options));
    }

    public static AppSettings Sanitize(in JsonElement? input, AppSettings fallback)
    {
        if (input is not { ValueKind: JsonValueKind.Object } element)
        {
            return fallback;
        }

        var next = fallback;
        if (element.TryGetProperty("closeBehavior", out var closeElement)
            && closeElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<CloseBehavior>(closeElement.GetString(), ignoreCase: true, out var closeBehavior))
        {
            next = next with { CloseBehavior = closeBehavior };
        }

        if (element.TryGetProperty("quality", out var qualityElement)
            && qualityElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<Quality>(qualityElement.GetString(), ignoreCase: true, out var quality))
        {
            next = next with { Quality = quality == Quality.Ultra ? Quality.Lossless : quality };
        }

        if (element.TryGetProperty("volume", out var volumeElement)
            && volumeElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(volumeElement.GetDouble()))
        {
            next = next with { Volume = Math.Min(1, Math.Max(0, volumeElement.GetDouble())) };
        }

        if (element.TryGetProperty("repeatMode", out var repeatElement)
            && repeatElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<RepeatMode>(repeatElement.GetString(), ignoreCase: true, out var repeatMode))
        {
            next = next with { RepeatMode = repeatMode };
        }

        if (element.TryGetProperty("shuffle", out var shuffleElement)
            && shuffleElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { Shuffle = shuffleElement.GetBoolean() };
        }

        if (element.TryGetProperty("syncHistory", out var syncElement)
            && syncElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { SyncHistory = syncElement.GetBoolean() };
        }

        if (element.TryGetProperty("thirdPartyLyrics", out var thirdPartyElement)
            && thirdPartyElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { ThirdPartyLyrics = thirdPartyElement.GetBoolean() };
        }

        if (element.TryGetProperty("taskbarMediaControls", out var taskbarElement)
            && taskbarElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { TaskbarMediaControls = taskbarElement.GetBoolean() };
        }

        if (element.TryGetProperty("launchOnStartup", out var launchElement)
            && launchElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { LaunchOnStartup = launchElement.GetBoolean() };
        }

        if (element.TryGetProperty("appearance", out var appearanceElement)
            && appearanceElement.ValueKind == JsonValueKind.Object)
        {
            next = next with { Appearance = SanitizeAppearance(appearanceElement, next.Appearance) };
        }

        if (element.TryGetProperty("shortcuts", out var shortcutsElement))
        {
            JsonElement? shortcutsInput = shortcutsElement.ValueKind == JsonValueKind.Object ? shortcutsElement : null;
            next = next with { Shortcuts = Shortcuts.SanitizeShortcuts(shortcutsInput, next.Shortcuts) };
        }

        if (element.TryGetProperty("desktopLyrics", out var lyricsElement)
            && lyricsElement.ValueKind == JsonValueKind.Object)
        {
            next = next with { DesktopLyrics = SanitizeDesktopLyrics(lyricsElement, next.DesktopLyrics) };
        }

        if (element.TryGetProperty("taskbarPlayer", out var taskbarPlayerElement)
            && taskbarPlayerElement.ValueKind == JsonValueKind.Object)
        {
            next = next with { TaskbarPlayer = SanitizeTaskbarPlayer(taskbarPlayerElement, next.TaskbarPlayer) };
        }

        if (element.TryGetProperty("download", out var downloadElement)
            && downloadElement.ValueKind == JsonValueKind.Object)
        {
            next = next with { Download = SanitizeDownload(downloadElement, next.Download) };
        }

        if (element.TryGetProperty("audioOutput", out var audioOutputElement)
            && audioOutputElement.ValueKind == JsonValueKind.Object)
        {
            next = next with { AudioOutput = SanitizeAudioOutput(audioOutputElement, next.AudioOutput) };
        }

        if (element.TryGetProperty("update", out var updateElement)
            && updateElement.ValueKind == JsonValueKind.Object)
        {
            next = next with { Update = SanitizeUpdate(updateElement, next.Update) };
        }

        if (element.TryGetProperty("dailyRecommendClientVersion", out var dailyVersionElement)
            && dailyVersionElement.ValueKind == JsonValueKind.String)
        {
            var raw = dailyVersionElement.GetString()?.Trim();
            if (string.Equals(raw, MusicClient.DailyRecommendVersion12, StringComparison.Ordinal)
                || string.Equals(raw, MusicClient.DailyRecommendVersion15, StringComparison.Ordinal))
            {
                next = next with { DailyRecommendClientVersion = raw! };
            }
        }

        if (element.TryGetProperty("listenNowLyricsAlignment", out var alignElement)
            && alignElement.ValueKind == JsonValueKind.String)
        {
            var align = alignElement.GetString()?.Trim().ToLowerInvariant();
            if (align == "left")
            {
                next = next with { ListenNowLyricsAlignment = LyricsAlignment.Left };
            }
            else if (align == "center")
            {
                next = next with { ListenNowLyricsAlignment = LyricsAlignment.Center };
            }
        }

        return next;
    }

    public static UpdateSettings SanitizeUpdate(in JsonElement element, UpdateSettings fallback)
    {
        var next = fallback;
        if (element.TryGetProperty("autoCheckOnStartup", out var autoCheckElement)
            && autoCheckElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { AutoCheckOnStartup = autoCheckElement.GetBoolean() };
        }

        if (element.TryGetProperty("customFeedUrl", out var feedElement)
            && feedElement.ValueKind == JsonValueKind.String)
        {
            next = next with { CustomFeedUrl = UpdateFeedPlanner.CleanCustomFeedUrl(feedElement.GetString()) };
        }

        return next;
    }

    public static DownloadSettings SanitizeDownload(in JsonElement element, DownloadSettings fallback)
    {
        var next = fallback;
        if (element.TryGetProperty("directory", out var directoryElement)
            && directoryElement.ValueKind == JsonValueKind.String)
        {
            var candidate = (directoryElement.GetString() ?? string.Empty).Trim();
            if (candidate.Length > 0 && candidate.Length <= 500)
            {
                next = next with { Directory = candidate };
            }
        }

        if (element.TryGetProperty("quality", out var qualityElement))
        {
            if (qualityElement.ValueKind == JsonValueKind.String
                && TryParseDownloadQuality(qualityElement.GetString(), out var quality))
            {
                next = next with { Quality = quality };
            }
            else if (qualityElement.ValueKind == JsonValueKind.Null)
            {
                next = next with { Quality = null };
            }
        }

        return next;
    }

    public static AudioOutputSettings SanitizeAudioOutput(in JsonElement element, AudioOutputSettings fallback)
    {
        var next = fallback;
        if (element.TryGetProperty("deviceId", out var deviceElement)
            && deviceElement.ValueKind == JsonValueKind.String)
        {
            var candidate = CleanDeviceText(deviceElement.GetString(), AudioOutputSettings.MaxDeviceIdLength);
            next = next with { DeviceId = candidate };
        }

        if (element.TryGetProperty("deviceName", out var nameElement)
            && nameElement.ValueKind == JsonValueKind.String)
        {
            var candidate = CleanDeviceText(nameElement.GetString(), AudioOutputSettings.MaxDeviceNameLength);
            next = next with { DeviceName = candidate };
        }

        return next;
    }

    private static string CleanDeviceText(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var cleaned = new string(value.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return cleaned.Length > maxLength ? cleaned[..maxLength] : cleaned;
    }

    private static bool TryParseDownloadQuality(string? text, out Quality? quality)
    {
        switch (text)
        {
            case "standard":
                quality = Quality.Standard;
                return true;
            case "hq":
                quality = Quality.Hq;
                return true;
            case "lossless":
            case "ultra":
                quality = Quality.Lossless;
                return true;
            default:
                quality = null;
                return false;
        }
    }

    public static AppearanceSettings SanitizeAppearance(in JsonElement element, AppearanceSettings fallback)
    {
        var next = fallback;
        if (element.TryGetProperty("accent", out var accentElement)
            && accentElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<AccentName>(accentElement.GetString(), ignoreCase: true, out var accent))
        {
            next = next with { Accent = accent };
        }

        if (element.TryGetProperty("panelOpacity", out var opacityElement)
            && opacityElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(opacityElement.GetDouble()))
        {
            next = next with { PanelOpacity = Math.Min(1, Math.Max(0.55, opacityElement.GetDouble())) };
        }

        if (element.TryGetProperty("cornerRadius", out var radiusElement)
            && radiusElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(radiusElement.GetDouble()))
        {
            next = next with { CornerRadius = Math.Min(18, Math.Max(0, radiusElement.GetDouble())) };
        }

        if (element.TryGetProperty("fontScale", out var scaleElement)
            && scaleElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(scaleElement.GetDouble()))
        {
            next = next with { FontScale = Math.Min(1.2, Math.Max(0.85, scaleElement.GetDouble())) };
        }

        if (element.TryGetProperty("fontFamily", out var fontElement)
            && fontElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<FontChoice>(fontElement.GetString(), ignoreCase: true, out var fontChoice))
        {
            next = next with { FontFamily = fontChoice };
        }

        if (element.TryGetProperty("customAccent", out var customAccentElement)
            && customAccentElement.ValueKind == JsonValueKind.String)
        {
            var candidate = (customAccentElement.GetString() ?? string.Empty).Trim();
            if (HexColor.IsMatch(candidate))
            {
                next = next with { CustomAccent = candidate.ToLowerInvariant() };
            }
        }

        if (element.TryGetProperty("customFont", out var customFontElement)
            && customFontElement.ValueKind == JsonValueKind.String)
        {
            next = next with { CustomFont = CleanCustomFont(customFontElement.GetString()) };
        }

        if (element.TryGetProperty("theme", out var themeElement)
            && themeElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<ThemeMode>(themeElement.GetString(), ignoreCase: true, out var theme))
        {
            next = next with { Theme = theme };
        }

        return next;
    }

    public static DesktopLyricsSettings SanitizeDesktopLyrics(in JsonElement element, DesktopLyricsSettings fallback)
    {
        var next = fallback;
        if (element.TryGetProperty("enabled", out var enabledElement)
            && enabledElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { Enabled = enabledElement.GetBoolean() };
        }

        if (element.TryGetProperty("locked", out var lockedElement)
            && lockedElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { Locked = lockedElement.GetBoolean() };
        }

        if (element.TryGetProperty("position", out var positionElement))
        {
            next = next with { Position = ParsePosition(positionElement) };
        }

        if (element.TryGetProperty("fontColor", out var colorElement)
            && colorElement.ValueKind == JsonValueKind.String)
        {
            var candidate = (colorElement.GetString() ?? string.Empty).Trim();
            if (HexColor.IsMatch(candidate))
            {
                next = next with { FontColor = candidate.ToLowerInvariant() };
            }
        }

        if (element.TryGetProperty("backgroundOpacity", out var backgroundElement)
            && backgroundElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(backgroundElement.GetDouble()))
        {
            next = next with { BackgroundOpacity = Math.Min(1, Math.Max(0, backgroundElement.GetDouble())) };
        }

        return next;
    }

    public static TaskbarPlayerSettings SanitizeTaskbarPlayer(in JsonElement element, TaskbarPlayerSettings fallback)
    {
        var next = fallback;
        if (element.TryGetProperty("backgroundColor", out var backgroundElement)
            && backgroundElement.ValueKind == JsonValueKind.String)
        {
            var candidate = (backgroundElement.GetString() ?? string.Empty).Trim();
            if (HexColor.IsMatch(candidate))
            {
                next = next with { BackgroundColor = candidate.ToLowerInvariant() };
            }
        }

        if (element.TryGetProperty("backgroundOpacity", out var opacityElement)
            && opacityElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(opacityElement.GetDouble()))
        {
            next = next with { BackgroundOpacity = Math.Min(1, Math.Max(0, opacityElement.GetDouble())) };
        }

        if (element.TryGetProperty("fontColor", out var fontElement)
            && fontElement.ValueKind == JsonValueKind.String)
        {
            var candidate = (fontElement.GetString() ?? string.Empty).Trim();
            if (HexColor.IsMatch(candidate))
            {
                next = next with { FontColor = candidate.ToLowerInvariant() };
            }
        }

        if (element.TryGetProperty("iconColor", out var iconElement)
            && iconElement.ValueKind == JsonValueKind.String)
        {
            var candidate = (iconElement.GetString() ?? string.Empty).Trim();
            if (HexColor.IsMatch(candidate))
            {
                next = next with { IconColor = candidate.ToLowerInvariant() };
            }
        }

        if (element.TryGetProperty("side", out var sideElement)
            && sideElement.ValueKind == JsonValueKind.String
            && Enum.TryParse<TaskbarPlayerSide>(sideElement.GetString(), ignoreCase: true, out var side))
        {
            next = next with { Side = side };
        }

        if (element.TryGetProperty("showLyrics", out var showLyricsElement)
            && showLyricsElement.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            next = next with { ShowLyrics = showLyricsElement.GetBoolean() };
        }

        if (element.TryGetProperty("cardWidth", out var cardWidthElement)
            && cardWidthElement.ValueKind == JsonValueKind.Number
            && double.IsFinite(cardWidthElement.GetDouble()))
        {
            next = next with
            {
                CardWidth = Math.Clamp(
                    cardWidthElement.GetDouble(),
                    TaskbarPlayerSettings.MinCardWidth,
                    TaskbarPlayerSettings.MaxCardWidth),
            };
        }

        return next;
    }

    public static string CleanCustomFont(string? value)
    {
        var cleaned = (value ?? string.Empty)
            .Replace("\"", string.Empty)
            .Replace("'", string.Empty)
            .Replace("\\", string.Empty)
            .Replace(";", string.Empty)
            .Replace("{", string.Empty)
            .Replace("}", string.Empty)
            .Replace("<", string.Empty)
            .Replace(">", string.Empty)
            .Trim();
        return cleaned.Length > 80 ? cleaned[..80] : cleaned;
    }

    private static LyricPosition? ParsePosition(in JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object
            || !element.TryGetProperty("x", out var xElement)
            || !element.TryGetProperty("y", out var yElement)
            || xElement.ValueKind != JsonValueKind.Number
            || yElement.ValueKind != JsonValueKind.Number
            || !xElement.TryGetInt32(out var x)
            || !yElement.TryGetInt32(out var y)
            || Math.Abs(x) > 32768
            || Math.Abs(y) > 32768)
        {
            return null;
        }

        return new LyricPosition(x, y);
    }
}
