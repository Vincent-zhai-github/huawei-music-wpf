using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private static readonly AppearanceSettings FallbackAppearance =
        new(AccentName.Blue, 0.8, 4, 1.1, FontChoice.Mono, "#c8202e", string.Empty, ThemeMode.Dark);

    private static readonly ShortcutsSettings FallbackShortcuts =
        new("Control+Alt+K", "Control+Alt+Right", "Control+Alt+Left", "Control+Alt+Up",
            "Control+Alt+Down", "Control+Alt+M", "Control+Alt+L");

    private static readonly AppSettings Fallback = new(
        CloseBehavior.Tray, Quality.Hq, 0.5, RepeatMode.All, true, false, true, true,
        FallbackAppearance, FallbackShortcuts,
        new DesktopLyricsSettings(true, true, new LyricPosition(30, 40), "#ffe680", 0.7),
        new TaskbarPlayerSettings("#1b1d21", 0.9, "#ffffff", "#ffe680", TaskbarPlayerSide.Left, false, 240),
        new DownloadSettings(@"D:\参考音乐库", Quality.Lossless),
        new AudioOutputSettings(@"\\?\SWD#MMDEVAPI#probe", "测试扬声器"),
        true,
        new UpdateSettings(true, string.Empty));

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"music-settings-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private async Task WriteSettingsDataAsync(string dataJson)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "settings.json"),
            $$"""{"schemaVersion":1,"data":{{dataJson}}}""");
    }

    [Fact]
    public void DefaultsMatchTheLegacyPlaybackValues()
    {
        var defaults = SettingsStore.Defaults;
        Assert.Equal(CloseBehavior.Quit, defaults.CloseBehavior);
        Assert.Equal(Quality.Standard, defaults.Quality);
        Assert.Equal(0.85, defaults.Volume);
        Assert.Equal(RepeatMode.Off, defaults.RepeatMode);
        Assert.False(defaults.Shuffle);
        Assert.True(defaults.SyncHistory);
        Assert.True(defaults.ThirdPartyLyrics);
        Assert.True(defaults.TaskbarMediaControls);
        Assert.False(defaults.LaunchOnStartup);
        Assert.Equal(
            new AppearanceSettings(AccentName.Red, 1, 11, 1, FontChoice.Sans, "#c8202e", string.Empty, ThemeMode.Light),
            defaults.Appearance);
        Assert.Equal(Shortcuts.DefaultShortcuts, defaults.Shortcuts);
        Assert.Equal(
            new DesktopLyricsSettings(false, false, null, "#ffffff", 0.55),
            defaults.DesktopLyrics);
        Assert.Equal(
            new TaskbarPlayerSettings(
                "#1b1d21", 0.94, "#ffffff", "#ffffff", TaskbarPlayerSide.Right, true,
                TaskbarPlayerSettings.DefaultCardWidth),
            defaults.TaskbarPlayer);
        Assert.EndsWith("华为音乐", defaults.Download.Directory, StringComparison.Ordinal);
        Assert.Null(defaults.Download.Quality);
        Assert.Equal(new AudioOutputSettings("", ""), defaults.AudioOutput);
    }

    [Fact]
    public async Task LoadReturnsDefaultsWhenNothingUsableIsStored()
    {
        Assert.Equal(SettingsStore.Defaults, await SettingsStore.LoadAsync(_directory));
        await WriteSettingsDataAsync("\"x\"");
        Assert.Equal(SettingsStore.Defaults, await SettingsStore.LoadAsync(_directory));
        await File.WriteAllTextAsync(Path.Combine(_directory, "settings.json"), "not-json");
        Assert.Equal(SettingsStore.Defaults, await SettingsStore.LoadAsync(_directory));
    }

    [Fact]
    public void UnknownValuesKeepTheFallback()
    {
        using var document = JsonDocument.Parse(
            """{"closeBehavior":"minimize","quality":"flac24bit","repeatMode":"loop","shuffle":1,"syncHistory":"yes","volume":"loud","thirdPartyLyrics":"no","taskbarMediaControls":"no","launchOnStartup":"yes"}""");
        Assert.Equal(Fallback, SettingsStore.Sanitize(document.RootElement, Fallback));
    }

    [Fact]
    public async Task VolumeClampsIntoTheUnitRange()
    {
        await WriteSettingsDataAsync("""{"volume":-0.5}""");
        Assert.Equal(0, (await SettingsStore.LoadAsync(_directory)).Volume);
        await WriteSettingsDataAsync("""{"volume":1.5}""");
        Assert.Equal(1, (await SettingsStore.LoadAsync(_directory)).Volume);
        await WriteSettingsDataAsync("""{"volume":0.25}""");
        Assert.Equal(0.25, (await SettingsStore.LoadAsync(_directory)).Volume);
    }

    [Fact]
    public void PartialDataMergesOverTheFallback()
    {
        using var document = JsonDocument.Parse(
            """{"quality":"lossless","volume":0.1,"thirdPartyLyrics":false,"taskbarMediaControls":false,"launchOnStartup":false}""");
        var next = SettingsStore.Sanitize(document.RootElement, Fallback);
        Assert.Equal(Quality.Lossless, next.Quality);
        Assert.Equal(0.1, next.Volume);
        Assert.False(next.ThirdPartyLyrics);
        Assert.False(next.TaskbarMediaControls);
        Assert.False(next.LaunchOnStartup);
        Assert.Equal(CloseBehavior.Tray, next.CloseBehavior);
        Assert.Equal(RepeatMode.All, next.RepeatMode);
        Assert.True(next.Shuffle);
        Assert.False(next.SyncHistory);
        Assert.Equal(FallbackAppearance, next.Appearance);
        Assert.Equal(FallbackShortcuts, next.Shortcuts);
        Assert.Equal(Fallback.DesktopLyrics, next.DesktopLyrics);
        Assert.Equal(Fallback.TaskbarPlayer, next.TaskbarPlayer);
    }

    [Fact]
    public void StoredUltraQualityFallsBackToLossless()
    {
        var next = SettingsStore.Sanitize(Parse("""{"quality":"ultra"}"""), SettingsStore.Defaults);
        Assert.Equal(Quality.Lossless, next.Quality);
    }

    [Fact]
    public async Task HiResQualityRoundTripsInPlaybackAndDownloadSettings()
    {
        var settings = SettingsStore.Defaults with
        {
            Quality = Quality.HiRes,
            Download = new DownloadSettings(@"D:\HiRes", Quality.HiRes),
        };
        await SettingsStore.SaveAsync(_directory, settings);
        var loaded = await SettingsStore.LoadAsync(_directory);
        Assert.Equal(Quality.HiRes, loaded.Quality);
        Assert.Equal(Quality.HiRes, loaded.Download.Quality);
    }

    [Fact]
    public async Task SaveRoundTripsAndWritesLegacyCodes()
    {
        var settings = SettingsStore.Defaults with
        {
            Quality = Quality.Lossless,
            Volume = 0.4,
            RepeatMode = RepeatMode.One,
            Shuffle = true,
            SyncHistory = false,
            ThirdPartyLyrics = false,
            TaskbarMediaControls = false,
            LaunchOnStartup = true,
            TaskbarPlayer = new TaskbarPlayerSettings(
                "#ffffff", 0.5, "#1b1d21", "#c8202e", TaskbarPlayerSide.Left, false, 280),
            CloseBehavior = CloseBehavior.Tray,
        };
        await SettingsStore.SaveAsync(_directory, settings);
        Assert.Equal(settings, await SettingsStore.LoadAsync(_directory));
        var raw = await File.ReadAllTextAsync(Path.Combine(_directory, "settings.json"));
        Assert.Contains("\"quality\":\"lossless\"", raw);
        Assert.Contains("\"repeatMode\":\"one\"", raw);
        Assert.Contains("\"closeBehavior\":\"tray\"", raw);
        Assert.Contains("\"thirdPartyLyrics\":false", raw);
        Assert.Contains("\"taskbarMediaControls\":false", raw);
        Assert.Contains("\"backgroundColor\":\"#ffffff\"", raw);
        Assert.Contains("\"backgroundOpacity\":0.5", raw);
        Assert.Contains("\"fontColor\":\"#1b1d21\"", raw);
        Assert.Contains("\"iconColor\":\"#c8202e\"", raw);
        Assert.Contains("\"showLyrics\":false", raw);
        Assert.Contains("\"side\":\"left\"", raw);
        Assert.Contains("\"cardWidth\":280", raw);
        Assert.Contains("\"accent\":\"red\"", raw);
        Assert.Contains("\"play-pause\":\"Control+Alt+P\"", raw);
    }

    [Fact]
    public async Task SaveSanitizesOutOfRangeValues()
    {
        await SettingsStore.SaveAsync(
            _directory, SettingsStore.Defaults with { Volume = 1.5 });
        Assert.Equal(1, (await SettingsStore.LoadAsync(_directory)).Volume);
    }

    [Fact]
    public void AppearanceClampsRangesAndRejectsUnknownValues()
    {
        var defaults = SettingsStore.Defaults.Appearance;
        var kept = SettingsStore.SanitizeAppearance(
            Parse("""{"accent":"blue","panelOpacity":0.7,"cornerRadius":18,"fontScale":1.15,"fontFamily":"serif"}"""),
            defaults);
        Assert.Equal(new AppearanceSettings(AccentName.Blue, 0.7, 18, 1.15, FontChoice.Serif, "#c8202e", string.Empty, ThemeMode.Light), kept);

        var clamped = SettingsStore.SanitizeAppearance(
            Parse("""{"accent":"pink","panelOpacity":9,"cornerRadius":-4,"fontScale":0.1,"fontFamily":"comic"}"""),
            defaults);
        Assert.Equal(new AppearanceSettings(AccentName.Red, 1, 0, 0.85, FontChoice.Sans, "#c8202e", string.Empty, ThemeMode.Light), clamped);

        var patched = SettingsStore.SanitizeAppearance(
            Parse("""{"accent":"green"}"""), FallbackAppearance);
        Assert.Equal(AccentName.Green, patched.Accent);
        Assert.Equal(0.8, patched.PanelOpacity);
        Assert.Equal(4, patched.CornerRadius);
        Assert.Equal(1.1, patched.FontScale);
        Assert.Equal(FontChoice.Mono, patched.FontFamily);
        Assert.Equal("#c8202e", patched.CustomAccent);
        Assert.Equal(string.Empty, patched.CustomFont);
        Assert.Equal(ThemeMode.Dark, patched.Theme);
    }

    [Fact]
    public void ThemeModeDefaultsToLightAndRejectsUnknownValues()
    {
        var defaults = SettingsStore.Defaults.Appearance;
        Assert.Equal(ThemeMode.Light, defaults.Theme);
        Assert.Equal(
            ThemeMode.Dark,
            SettingsStore.SanitizeAppearance(Parse("""{"theme":"dark"}"""), defaults).Theme);
        Assert.Equal(
            ThemeMode.System,
            SettingsStore.SanitizeAppearance(Parse("""{"theme":"system"}"""), defaults).Theme);
        Assert.Equal(
            ThemeMode.Light,
            SettingsStore.SanitizeAppearance(Parse("""{"theme":"midnight"}"""), defaults).Theme);
        Assert.Equal(
            ThemeMode.Dark,
            SettingsStore.SanitizeAppearance(Parse("""{"theme":7}"""), FallbackAppearance).Theme);
    }

    [Fact]
    public void APartialAppearancePatchNeverResetsUnrelatedSettings()
    {
        var baseSettings = SettingsStore.Sanitize(
            Parse("""{"quality":"lossless"}"""), SettingsStore.Defaults);
        var next = SettingsStore.Sanitize(
            Parse("""{"appearance":{"fontScale":1.2}}"""), baseSettings);
        Assert.Equal(Quality.Lossless, next.Quality);
        Assert.Equal(1.2, next.Appearance.FontScale);
        Assert.Equal(AccentName.Red, next.Appearance.Accent);
    }

    [Fact]
    public void ACustomAccentColourAndFontFamilyAreValidatedNotTrusted()
    {
        var defaults = SettingsStore.Defaults.Appearance;
        Assert.Equal(
            "#abc123",
            SettingsStore.SanitizeAppearance(Parse("""{"accent":"custom","customAccent":"#AbC123"}"""), defaults).CustomAccent);
        Assert.Equal(
            "#c8202e",
            SettingsStore.SanitizeAppearance(
                Parse("""{"accent":"custom","customAccent":"javascript:alert(1)"}"""), defaults).CustomAccent);
        Assert.Equal(
            "#c8202e",
            SettingsStore.SanitizeAppearance(
                Parse("""{"accent":"custom","customAccent":"rgb(1,2,3)"}"""), defaults).CustomAccent);
        Assert.Equal(
            "Source Han Sans SC",
            SettingsStore.SanitizeAppearance(
                Parse("""{"fontFamily":"custom","customFont":"Source Han Sans SC"}"""), defaults).CustomFont);

        var cleaned = SettingsStore.SanitizeAppearance(
            Parse("""{"fontFamily":"custom","customFont":"Bad\"; } body { color: red"}"""), defaults).CustomFont;
        Assert.DoesNotContain("\"", cleaned);
        Assert.DoesNotContain("'", cleaned);
        Assert.DoesNotContain("\\", cleaned);
        Assert.DoesNotContain(";", cleaned);
        Assert.DoesNotContain("{", cleaned);
        Assert.DoesNotContain("}", cleaned);
        Assert.DoesNotContain("<", cleaned);
        Assert.DoesNotContain(">", cleaned);
        Assert.StartsWith("Bad", cleaned, StringComparison.Ordinal);

        Assert.Equal(
            80,
            SettingsStore.SanitizeAppearance(
                Parse($$"""{"fontFamily":"custom","customFont":"{{new string('x', 200)}}"}"""), defaults)
                .CustomFont.Length);
    }

    [Fact]
    public void DesktopLyricsValuesAreSanitized()
    {
        var defaults = SettingsStore.Defaults.DesktopLyrics;
        var kept = SettingsStore.SanitizeDesktopLyrics(
            Parse("""{"enabled":true,"locked":false,"position":{"x":100,"y":-200},"fontColor":"#FFE680","backgroundOpacity":0.3}"""),
            defaults);
        Assert.True(kept.Enabled);
        Assert.False(kept.Locked);
        Assert.Equal(new LyricPosition(100, -200), kept.Position);
        Assert.Equal("#ffe680", kept.FontColor);
        Assert.Equal(0.3, kept.BackgroundOpacity);

        var clamped = SettingsStore.SanitizeDesktopLyrics(
            Parse("""{"backgroundOpacity":5,"fontColor":"nope"}"""), Fallback.DesktopLyrics);
        Assert.Equal(1, clamped.BackgroundOpacity);
        Assert.Equal("#ffe680", clamped.FontColor);

        Assert.Null(SettingsStore.SanitizeDesktopLyrics(
            Parse("""{"position":{"x":1.5,"y":2}}"""), Fallback.DesktopLyrics).Position);
        Assert.Null(SettingsStore.SanitizeDesktopLyrics(
            Parse("""{"position":{"x":99999,"y":0}}"""), Fallback.DesktopLyrics).Position);
        Assert.Null(SettingsStore.SanitizeDesktopLyrics(
            Parse("""{"position":"corner"}"""), Fallback.DesktopLyrics).Position);
    }

    [Fact]
    public void TaskbarPlayerColorsAreSanitized()
    {
        var defaults = SettingsStore.Defaults.TaskbarPlayer;
        var kept = SettingsStore.SanitizeTaskbarPlayer(
            Parse("""{"backgroundColor":"#FFFFFF","backgroundOpacity":0.4,"fontColor":"#1B1D21","iconColor":"#C8202E","side":"left","showLyrics":false,"cardWidth":200}"""),
            defaults);
        Assert.Equal("#ffffff", kept.BackgroundColor);
        Assert.Equal(0.4, kept.BackgroundOpacity);
        Assert.Equal("#1b1d21", kept.FontColor);
        Assert.Equal("#c8202e", kept.IconColor);
        Assert.Equal(TaskbarPlayerSide.Left, kept.Side);
        Assert.False(kept.ShowLyrics);
        Assert.Equal(200, kept.CardWidth);

        var rejected = SettingsStore.SanitizeTaskbarPlayer(
            Parse("""{"backgroundColor":"red","backgroundOpacity":5,"fontColor":"#fff","iconColor":"javascript:alert(1)","side":"middle","showLyrics":"yes","cardWidth":"wide"}"""),
            defaults);
        Assert.Equal("#1b1d21", rejected.BackgroundColor);
        Assert.Equal(1, rejected.BackgroundOpacity);
        Assert.Equal("#ffffff", rejected.FontColor);
        Assert.Equal("#ffffff", rejected.IconColor);
        Assert.Equal(TaskbarPlayerSide.Right, rejected.Side);
        Assert.True(rejected.ShowLyrics);
        Assert.Equal(TaskbarPlayerSettings.DefaultCardWidth, rejected.CardWidth);

        Assert.Equal(
            TaskbarPlayerSettings.MaxCardWidth,
            SettingsStore.SanitizeTaskbarPlayer(Parse("""{"cardWidth":999}"""), defaults).CardWidth);
        Assert.Equal(
            TaskbarPlayerSettings.MinCardWidth,
            SettingsStore.SanitizeTaskbarPlayer(Parse("""{"cardWidth":40}"""), defaults).CardWidth);

        var merged = SettingsStore.Sanitize(
            Parse("""{"taskbarPlayer":{"fontColor":"#ffe680"}}"""), SettingsStore.Defaults);
        Assert.Equal("#ffe680", merged.TaskbarPlayer.FontColor);
        Assert.Equal("#1b1d21", merged.TaskbarPlayer.BackgroundColor);
        Assert.Equal(TaskbarPlayerSide.Right, merged.TaskbarPlayer.Side);
        Assert.True(merged.TaskbarPlayer.ShowLyrics);

        var sideMerged = SettingsStore.Sanitize(
            Parse("""{"taskbarPlayer":{"side":"left"}}"""), SettingsStore.Defaults);
        Assert.Equal(TaskbarPlayerSide.Left, sideMerged.TaskbarPlayer.Side);
    }

    [Fact]
    public void ShortcutsAreSanitizedThroughTheSharedRules()
    {
        var next = SettingsStore.Sanitize(
            Parse("""{"shortcuts":{"play-pause":"Control+Alt+9","previous":"","mute":"Alt+F4"}}"""), Fallback);
        Assert.Equal("Control+Alt+9", next.Shortcuts.PlayPause);
        Assert.Equal("", next.Shortcuts.Previous);
        Assert.Equal("Alt+F4", next.Shortcuts.Mute);
        Assert.Equal("Control+Alt+Right", next.Shortcuts.Next);
        Assert.Equal("Control+Alt+L", next.Shortcuts.Like);
    }

    [Fact]
    public void DownloadValuesAreSanitized()
    {
        var defaults = SettingsStore.Defaults.Download;
        var kept = SettingsStore.SanitizeDownload(
            Parse("""{"directory":"E:\\音乐\\下载","quality":"hq"}"""), defaults);
        Assert.Equal(@"E:\音乐\下载", kept.Directory);
        Assert.Equal(Quality.Hq, kept.Quality);

        Assert.Equal(
            Quality.Lossless,
            SettingsStore.SanitizeDownload(Parse("""{"quality":"ultra"}"""), defaults).Quality);
        Assert.Null(
            SettingsStore.SanitizeDownload(Parse("""{"quality":"follow"}"""), defaults).Quality);
        Assert.Null(
            SettingsStore.SanitizeDownload(Parse("""{"quality":null}"""), defaults).Quality);
        Assert.Null(
            SettingsStore.SanitizeDownload(Parse("""{"quality":7}"""), defaults).Quality);
        Assert.Equal(
            Quality.Lossless,
            SettingsStore.SanitizeDownload(
                Parse("""{"quality":"lossless"}"""), new DownloadSettings(defaults.Directory, Quality.Hq)).Quality);

        var rejected = SettingsStore.SanitizeDownload(
            Parse("""{"directory":"   ","quality":"flac"}"""), new DownloadSettings(@"D:\回退", Quality.Hq));
        Assert.Equal(@"D:\回退", rejected.Directory);
        Assert.Equal(Quality.Hq, rejected.Quality);

        var tooLong = SettingsStore.SanitizeDownload(
            Parse($$"""{"directory":"{{new string('x', 600)}}"}"""), new DownloadSettings(@"D:\回退", null));
        Assert.Equal(@"D:\回退", tooLong.Directory);

        var merged = SettingsStore.Sanitize(
            Parse("""{"download":{"quality":"standard"}}"""), SettingsStore.Defaults);
        Assert.Equal(Quality.Standard, merged.Download.Quality);
        Assert.EndsWith("华为音乐", merged.Download.Directory, StringComparison.Ordinal);

        var withoutBlock = SettingsStore.Sanitize(
            Parse("""{"quality":"hq"}"""), SettingsStore.Defaults);
        Assert.Equal(SettingsStore.Defaults.Download, withoutBlock.Download);
    }

    [Fact]
    public async Task SaveRoundTripsDownloadSettings()
    {
        var settings = SettingsStore.Defaults with
        {
            Download = new DownloadSettings(@"E:\音乐\我的下载", Quality.Hq),
        };
        await SettingsStore.SaveAsync(_directory, settings);
        Assert.Equal(settings, await SettingsStore.LoadAsync(_directory));
        var raw = await File.ReadAllTextAsync(Path.Combine(_directory, "settings.json"));
        Assert.Contains("\"quality\":\"hq\"", raw);
        Assert.Contains("\"download\":{", raw);
    }

    private static JsonElement Parse(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
