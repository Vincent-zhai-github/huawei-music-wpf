using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HuaweiMusic.Core;
using Microsoft.Win32;

namespace HuaweiMusic.Wpf;

public partial class SettingsPageControl : UserControl
{
    private static readonly (string Key, string Color)[] DesktopColors =
    [
        ("#ffffff", "#FFFFFF"),
        ("#ffe680", "#FFE680"),
        ("#a8d8ff", "#A8D8FF"),
        ("#ffb3c8", "#FFB3C8"),
        ("#b8f2c9", "#B8F2C9"),
    ];

    private static readonly (string Key, string Color)[] TaskbarBackgroundColors =
    [
        ("#1b1d21", "#1B1D21"),
        ("#000000", "#000000"),
        ("#2b2f38", "#2B2F38"),
        ("#7c3aed", "#7C3AED"),
        ("#c8202e", "#C8202E"),
        ("#ffffff", "#FFFFFF"),
    ];

    private static readonly (string Key, string Color)[] TaskbarTextColors =
    [
        ("#ffffff", "#FFFFFF"),
        ("#1b1d21", "#1B1D21"),
        ("#ffe680", "#FFE680"),
        ("#a8d8ff", "#A8D8FF"),
    ];

    private static readonly (AccentName Accent, string Color, string Label)[] AccentSwatches =
    [
        (AccentName.Red, "#c8202e", "绯红"),
        (AccentName.Blue, "#2563eb", "靛蓝"),
        (AccentName.Green, "#15803d", "松绿"),
        (AccentName.Amber, "#b45309", "琥珀"),
        (AccentName.Violet, "#6d28d9", "紫罗兰"),
    ];

    private AppContext? _ctx;
    private bool _syncing = true;
    private AppearanceSettings _draft = SettingsStore.Defaults.Appearance;
    private LyricsCache.CacheInfo? _cacheInfo;
    private IReadOnlyList<string> _systemFonts = Array.Empty<string>();
    private string? _renderedFontQuery;
    private string? _renderedCustomFont;
    private int _renderedFontCount = -1;
    private AudioOutputService.OutputDeviceInfo[] _audioDevices = Array.Empty<AudioOutputService.OutputDeviceInfo>();
    private string? _recordingAction;
    private Button? _recordingButton;
    private Button? _desktopCustomColor;
    private Button? _taskbarBackgroundCustom;
    private Button? _taskbarFontCustom;
    private Button? _taskbarIconCustom;
    private readonly Dictionary<string, (Button Button, TextBlock Hint)> _shortcutControls = new(StringComparer.Ordinal);

    public SettingsPageControl()
    {
        InitializeComponent();
    }

    public void Attach(AppContext ctx)
    {
        if (_ctx != null)
        {
            return;
        }

        _ctx = ctx;
        VersionText.Text = $"当前版本 {typeof(SettingsPageControl).Assembly.GetName().Version?.ToString(3) ?? "0.0.0"} · {AppName.Display}";
        BuildDesktopColorSwatches();
        BuildTaskbarColorSwatches();
        BuildAccentSwatches();
        BuildShortcutRows();
        AppServices.Settings.Changed += () => Dispatcher.BeginInvoke(() => Refresh(AppServices.Settings.Current));
        AppServices.Playback.AudioDevicesChanged += devices => Dispatcher.BeginInvoke(() => ReplaceDeviceItems(devices));
        AppServices.Updates.StateChanged += snapshot => Dispatcher.BeginInvoke(() => RenderUpdateState(snapshot));
        Refresh(AppServices.Settings.Current);
        RenderUpdateState(AppServices.Updates.State);
        SelectTab("general");
        _ = LoadCacheInfoAsync();
        _ = RefreshDeviceListAsync();
    }

    public void Activate()
    {
        Refresh(AppServices.Settings.Current);
        _ = LoadCacheInfoAsync();
        _ = RefreshDeviceListAsync();
    }

    private void Refresh(AppSettings settings)
    {
        _syncing = true;
        try
        {
            CloseBehaviorBox.SelectedIndex = settings.CloseBehavior == CloseBehavior.Tray ? 1 : 0;
            LaunchOnStartupCheck.IsChecked = settings.LaunchOnStartup;
            QualityBox.SelectedIndex = settings.Quality switch
            {
                Quality.Hq => 1,
                Quality.Lossless => 2,
                _ => 0,
            };
            DownloadQualityBox.SelectedIndex = settings.Download.Quality switch
            {
                Quality.Standard => 1,
                Quality.Hq => 2,
                Quality.Lossless => 3,
                _ => 0,
            };
            DownloadDirectoryText.Text = string.IsNullOrWhiteSpace(settings.Download.Directory)
                ? DownloadSettings.DefaultDirectory()
                : settings.Download.Directory;
            PlayModeBox.SelectedIndex = settings.Shuffle
                ? 3
                : settings.RepeatMode switch
                {
                    RepeatMode.One => 2,
                    RepeatMode.All => 1,
                    _ => 0,
                };
            SyncOutputDeviceSelection(settings.AudioOutput.DeviceId);
            SyncHistoryCheck.IsChecked = settings.SyncHistory;
            TaskbarMediaCheck.IsChecked = settings.TaskbarMediaControls;
            ThirdPartyCheck.IsChecked = settings.ThirdPartyLyrics;
            DesktopCheck.IsChecked = settings.DesktopLyrics.Enabled;
            DesktopOptions.Visibility = settings.DesktopLyrics.Enabled ? Visibility.Visible : Visibility.Collapsed;
            DesktopLockedCheck.IsChecked = settings.DesktopLyrics.Locked;
            HighlightDesktopColor(settings.DesktopLyrics.FontColor);
            DesktopOpacitySlider.Value = Math.Clamp(settings.DesktopLyrics.BackgroundOpacity, 0, 1);
            DesktopOpacityLabel.Text = $"歌词背景透明度 {Math.Round(settings.DesktopLyrics.BackgroundOpacity * 100)}%";
            TaskbarPlayerOptions.Visibility = settings.TaskbarMediaControls ? Visibility.Visible : Visibility.Collapsed;
            HighlightTaskbarColors(settings.TaskbarPlayer);
            HighlightTaskbarSideButtons(settings.TaskbarPlayer.Side);
            TaskbarLyricsCheck.IsChecked = settings.TaskbarPlayer.ShowLyrics;
            TaskbarOpacitySlider.Value = Math.Clamp(settings.TaskbarPlayer.BackgroundOpacity, 0, 1);
            TaskbarOpacityLabel.Text = $"背景不透明度 {Math.Round(settings.TaskbarPlayer.BackgroundOpacity * 100)}%";
            RefreshShortcutLabels(settings.Shortcuts);
            RefreshAppearance(settings.Appearance);
            RefreshCacheButtons();
            AutoCheckUpdateCheck.IsChecked = settings.Update.AutoCheckOnStartup;
            if (!CustomFeedBox.IsKeyboardFocusWithin)
            {
                CustomFeedBox.Text = settings.Update.CustomFeedUrl;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private async Task LoadCacheInfoAsync()
    {
        if (_ctx == null)
        {
            return;
        }

        try
        {
            var info = await _ctx.Music.LyricFiles.InfoAsync().ConfigureAwait(true);
            _cacheInfo = info;
            CacheHintText.Text = $"{UiFormat.FormatBytes(info.Bytes)} · 网络 {info.Entries} 首 · 本地导入 {info.LocalEntries} 首";
        }
        catch
        {
            _cacheInfo = null;
            CacheHintText.Text = "正在读取缓存信息…";
        }

        RefreshCacheButtons();
    }

    private void RefreshCacheButtons()
    {
        ClearRemoteButton.IsEnabled = (_cacheInfo?.Entries ?? 0) > 0;
        ClearLocalButton.IsEnabled = ((_cacheInfo?.Entries ?? 0) > 0) || ((_cacheInfo?.LocalEntries ?? 0) > 0);
    }

    private async void OnClearCacheClick(object sender, RoutedEventArgs e)
    {
        var local = sender == ClearLocalButton;
        try
        {
            await _ctx!.Music.LyricFiles.ClearAsync(local).ConfigureAwait(true);
        }
        catch
        {
            _ctx?.Notice("清除歌词缓存失败，请重试。");
            return;
        }

        await LoadCacheInfoAsync().ConfigureAwait(true);
        _ctx?.Notice(local ? "已清除本地导入与网络歌词缓存。" : "已清除网络歌词缓存。");
    }

    private void SelectTab(string key)
    {
        GeneralPanel.Visibility = key == "general" ? Visibility.Visible : Visibility.Collapsed;
        PlaybackPanel.Visibility = key == "playback" ? Visibility.Visible : Visibility.Collapsed;
        DownloadPanel.Visibility = key == "download" ? Visibility.Visible : Visibility.Collapsed;
        LyricsPanel.Visibility = key == "lyrics" ? Visibility.Visible : Visibility.Collapsed;
        ShortcutsPanel.Visibility = key == "shortcuts" ? Visibility.Visible : Visibility.Collapsed;
        AppearancePanel.Visibility = key == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        AboutPanel.Visibility = key == "about" ? Visibility.Visible : Visibility.Collapsed;
        TabGeneral.Tag = key == "general" ? "active" : null;
        TabPlayback.Tag = key == "playback" ? "active" : null;
        TabDownload.Tag = key == "download" ? "active" : null;
        TabLyrics.Tag = key == "lyrics" ? "active" : null;
        TabShortcuts.Tag = key == "shortcuts" ? "active" : null;
        TabAppearance.Tag = key == "appearance" ? "active" : null;
        TabAbout.Tag = key == "about" ? "active" : null;
    }

    private void OnTabGeneralClick(object sender, RoutedEventArgs e) => SelectTab("general");

    private void OnTabPlaybackClick(object sender, RoutedEventArgs e) => SelectTab("playback");

    private void OnTabDownloadClick(object sender, RoutedEventArgs e) => SelectTab("download");

    private void OnTabLyricsClick(object sender, RoutedEventArgs e) => SelectTab("lyrics");

    private void OnTabShortcutsClick(object sender, RoutedEventArgs e) => SelectTab("shortcuts");

    private void OnTabAppearanceClick(object sender, RoutedEventArgs e) => SelectTab("appearance");

    private void OnTabAboutClick(object sender, RoutedEventArgs e) => SelectTab("about");

    private void OnLaunchOnStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = LaunchOnStartupCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s =>
            s.LaunchOnStartup == value ? s : s with { LaunchOnStartup = value });
    }

    private void OnCloseBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var tray = CloseBehaviorBox.SelectedIndex == 1;
        _ = AppServices.Settings.UpdateAsync(s => s with
        {
            CloseBehavior = tray ? CloseBehavior.Tray : CloseBehavior.Quit,
        });
    }

    private void OnQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var quality = QualityBox.SelectedIndex switch
        {
            1 => Quality.Hq,
            2 => Quality.Lossless,
            _ => Quality.Standard,
        };
        _ = AppServices.Settings.UpdateAsync(s => s with { Quality = quality });
    }

    private void OnDownloadQualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var quality = DownloadQualityBox.SelectedIndex switch
        {
            1 => (Quality?)Quality.Standard,
            2 => Quality.Hq,
            3 => Quality.Lossless,
            _ => null,
        };
        _ = AppServices.Settings.UpdateAsync(s => s with
        {
            Download = s.Download with { Quality = quality },
        });
    }

    private void OnDownloadDirectoryClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择下载目录" };
        var current = DownloadDirectoryText.Text;
        if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var directory = dialog.FolderName;
        DownloadDirectoryText.Text = directory;
        _ = AppServices.Settings.UpdateAsync(s => s with
        {
            Download = s.Download with { Directory = directory },
        });
    }

    private void OnPlayModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var mode = PlayModeBox.SelectedIndex switch
        {
            1 => PlaybackMode.RepeatAll,
            2 => PlaybackMode.RepeatOne,
            3 => PlaybackMode.Shuffle,
            _ => PlaybackMode.Sequential,
        };
        _ = AppServices.Playback.SetPlaybackModeAsync(mode);
    }

    private async Task RefreshDeviceListAsync()
    {
        IReadOnlyList<AudioOutputService.OutputDeviceInfo> devices;
        try
        {
            devices = await AppServices.Playback.ListAudioDevicesAsync().ConfigureAwait(true);
        }
        catch
        {
            return;
        }

        ReplaceDeviceItems(devices);
    }

    private void OnOutputDeviceDropDownOpened(object sender, EventArgs e)
    {
        _ = RefreshDeviceListAsync();
    }

    private void ReplaceDeviceItems(IReadOnlyList<AudioOutputService.OutputDeviceInfo> devices)
    {
        var items = devices.ToArray();
        if (SameDeviceItems(_audioDevices, items))
        {
            return;
        }

        _audioDevices = items;
        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            OutputDeviceBox.Items.Clear();
            OutputDeviceBox.Items.Add(new ComboBoxItem { Content = "跟随系统默认" });
            foreach (var device in _audioDevices)
            {
                OutputDeviceBox.Items.Add(new ComboBoxItem { Content = device.Name, ToolTip = device.Name });
            }

            SyncOutputDeviceSelection(AppServices.Settings.Current.AudioOutput.DeviceId);
        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    private static bool SameDeviceItems(AudioOutputService.OutputDeviceInfo[] current, AudioOutputService.OutputDeviceInfo[] updated)
    {
        if (current.Length != updated.Length)
        {
            return false;
        }

        for (var index = 0; index < current.Length; index++)
        {
            if (!string.Equals(current[index].Id, updated[index].Id, StringComparison.Ordinal)
                || !string.Equals(current[index].Name, updated[index].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private void SyncOutputDeviceSelection(string savedDeviceId)
    {
        if (OutputDeviceBox.Items.Count == 0)
        {
            return;
        }

        var index = 0;
        if (savedDeviceId.Length > 0)
        {
            for (var position = 0; position < _audioDevices.Length; position++)
            {
                if (string.Equals(_audioDevices[position].Id, savedDeviceId, StringComparison.Ordinal))
                {
                    index = position + 1;
                    break;
                }
            }
        }

        OutputDeviceBox.SelectedIndex = index;
    }

    private async void OnOutputDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || OutputDeviceBox.SelectedIndex < 0)
        {
            return;
        }

        var index = OutputDeviceBox.SelectedIndex;
        if (index == 0)
        {
            await AppServices.Playback.SetAudioOutputAsync(null, "").ConfigureAwait(true);
        }
        else if (index - 1 < _audioDevices.Length)
        {
            var device = _audioDevices[index - 1];
            await AppServices.Playback.SetAudioOutputAsync(device.Id, device.Name).ConfigureAwait(true);
        }
        else
        {
            return;
        }

        var wasSyncing = _syncing;
        _syncing = true;
        try
        {
            SyncOutputDeviceSelection(AppServices.Settings.Current.AudioOutput.DeviceId);
        }
        finally
        {
            _syncing = wasSyncing;
        }
    }

    private void OnSyncHistoryChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = SyncHistoryCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.SyncHistory == value ? s : s with { SyncHistory = value });
    }

    private void OnTaskbarMediaChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = TaskbarMediaCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.TaskbarMediaControls == value ? s : s with { TaskbarMediaControls = value });
    }

    private void OnThirdPartyChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = ThirdPartyCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.ThirdPartyLyrics == value ? s : s with { ThirdPartyLyrics = value });
    }

    private void OnDesktopEnabledChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = DesktopCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.DesktopLyrics.Enabled == value
            ? s
            : s with { DesktopLyrics = s.DesktopLyrics with { Enabled = value } });
    }

    private void OnDesktopLockedChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = DesktopLockedCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.DesktopLyrics.Locked == value
            ? s
            : s with { DesktopLyrics = s.DesktopLyrics with { Locked = value } });
    }

    private void OnDesktopOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        var value = e.NewValue;
        _ = AppServices.Settings.UpdateAsync(s => Math.Abs(s.DesktopLyrics.BackgroundOpacity - value) < 0.001
            ? s
            : s with { DesktopLyrics = s.DesktopLyrics with { BackgroundOpacity = value } });
    }

    private void BuildDesktopColorSwatches()
    {
        foreach (var (key, color) in DesktopColors)
        {
            var button = MakeSwatch(color, "SwatchButtonStyle");
            button.Tag = key;
            button.ToolTip = $"歌词颜色 {key}";
            button.Click += (_, _) => UpdateDesktopFontColor(key);
            DesktopColorRow.Children.Add(button);
        }

        _desktopCustomColor = MakeSwatch(AppServices.Settings.Current.DesktopLyrics.FontColor, "CustomSwatchStyle");
        _desktopCustomColor.ToolTip = "自定义歌词颜色";
        _desktopCustomColor.Click += OnDesktopCustomColorClick;
        DesktopColorRow.Children.Add(_desktopCustomColor);
    }

    private void OnDesktopCustomColorClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
        var current = AppServices.Settings.Current.DesktopLyrics.FontColor;
        try
        {
            dialog.Color = System.Drawing.ColorTranslator.FromHtml(current);
        }
        catch
        {
        }

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        UpdateDesktopFontColor($"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}");
    }

    private void UpdateDesktopFontColor(string hex)
    {
        _ = AppServices.Settings.UpdateAsync(s => s.DesktopLyrics.FontColor.Equals(hex, StringComparison.OrdinalIgnoreCase)
            ? s
            : s with { DesktopLyrics = s.DesktopLyrics with { FontColor = hex.ToLowerInvariant() } });
    }

    private void OnTaskbarOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        var value = e.NewValue;
        _ = AppServices.Settings.UpdateAsync(s => Math.Abs(s.TaskbarPlayer.BackgroundOpacity - value) < 0.001
            ? s
            : s with { TaskbarPlayer = s.TaskbarPlayer with { BackgroundOpacity = value } });
    }

    private void OnTaskbarWidthResetClick(object sender, RoutedEventArgs e)
    {
        _ = AppServices.Settings.UpdateAsync(s =>
            Math.Abs(s.TaskbarPlayer.CardWidth - TaskbarPlayerSettings.DefaultCardWidth) < 0.5
                ? s
                : s with { TaskbarPlayer = s.TaskbarPlayer with { CardWidth = TaskbarPlayerSettings.DefaultCardWidth } });
    }

    private void BuildTaskbarColorSwatches()
    {
        var current = AppServices.Settings.Current.TaskbarPlayer;

        foreach (var (key, color) in TaskbarBackgroundColors)
        {
            var button = MakeSwatch(color, "SwatchButtonStyle");
            button.Tag = key;
            button.ToolTip = $"背景颜色 {key}";
            button.Click += (_, _) => UpdateTaskbarBackground(key);
            TaskbarBackgroundRow.Children.Add(button);
        }

        _taskbarBackgroundCustom = MakeSwatch(current.BackgroundColor, "CustomSwatchStyle");
        _taskbarBackgroundCustom.ToolTip = "自定义背景颜色";
        _taskbarBackgroundCustom.Click += (_, _) => PickTaskbarColor("background");
        TaskbarBackgroundRow.Children.Add(_taskbarBackgroundCustom);

        foreach (var (key, color) in TaskbarTextColors)
        {
            var button = MakeSwatch(color, "SwatchButtonStyle");
            button.Tag = key;
            button.ToolTip = $"文字颜色 {key}";
            button.Click += (_, _) => UpdateTaskbarFont(key);
            TaskbarFontColorRow.Children.Add(button);
        }

        _taskbarFontCustom = MakeSwatch(current.FontColor, "CustomSwatchStyle");
        _taskbarFontCustom.ToolTip = "自定义文字颜色";
        _taskbarFontCustom.Click += (_, _) => PickTaskbarColor("font");
        TaskbarFontColorRow.Children.Add(_taskbarFontCustom);

        foreach (var (key, color) in TaskbarTextColors)
        {
            var button = MakeSwatch(color, "SwatchButtonStyle");
            button.Tag = key;
            button.ToolTip = $"按钮颜色 {key}";
            button.Click += (_, _) => UpdateTaskbarIcon(key);
            TaskbarIconColorRow.Children.Add(button);
        }

        _taskbarIconCustom = MakeSwatch(current.IconColor, "CustomSwatchStyle");
        _taskbarIconCustom.ToolTip = "自定义按钮颜色";
        _taskbarIconCustom.Click += (_, _) => PickTaskbarColor("icon");
        TaskbarIconColorRow.Children.Add(_taskbarIconCustom);
    }

    private void PickTaskbarColor(string target)
    {
        var current = AppServices.Settings.Current.TaskbarPlayer;
        var value = target switch
        {
            "background" => current.BackgroundColor,
            "font" => current.FontColor,
            _ => current.IconColor,
        };

        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
        try
        {
            dialog.Color = System.Drawing.ColorTranslator.FromHtml(value);
        }
        catch
        {
        }

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        var hex = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        switch (target)
        {
            case "background":
                UpdateTaskbarBackground(hex);
                break;
            case "font":
                UpdateTaskbarFont(hex);
                break;
            default:
                UpdateTaskbarIcon(hex);
                break;
        }
    }

    private void UpdateTaskbarBackground(string hex)
    {
        _ = AppServices.Settings.UpdateAsync(s => s.TaskbarPlayer.BackgroundColor.Equals(hex, StringComparison.OrdinalIgnoreCase)
            ? s
            : s with { TaskbarPlayer = s.TaskbarPlayer with { BackgroundColor = hex.ToLowerInvariant() } });
    }

    private void UpdateTaskbarFont(string hex)
    {
        _ = AppServices.Settings.UpdateAsync(s => s.TaskbarPlayer.FontColor.Equals(hex, StringComparison.OrdinalIgnoreCase)
            ? s
            : s with { TaskbarPlayer = s.TaskbarPlayer with { FontColor = hex.ToLowerInvariant() } });
    }

    private void UpdateTaskbarIcon(string hex)
    {
        _ = AppServices.Settings.UpdateAsync(s => s.TaskbarPlayer.IconColor.Equals(hex, StringComparison.OrdinalIgnoreCase)
            ? s
            : s with { TaskbarPlayer = s.TaskbarPlayer with { IconColor = hex.ToLowerInvariant() } });
    }

    private void HighlightTaskbarColors(TaskbarPlayerSettings appearance)
    {
        HighlightSwatchRow(TaskbarBackgroundRow, TaskbarBackgroundColors, appearance.BackgroundColor, _taskbarBackgroundCustom);
        HighlightSwatchRow(TaskbarFontColorRow, TaskbarTextColors, appearance.FontColor, _taskbarFontCustom);
        HighlightSwatchRow(TaskbarIconColorRow, TaskbarTextColors, appearance.IconColor, _taskbarIconCustom);
    }

    private void HighlightTaskbarSideButtons(TaskbarPlayerSide side)
    {
        TaskbarSideLeftButton.Tag = side == TaskbarPlayerSide.Left ? "active" : null;
        TaskbarSideRightButton.Tag = side == TaskbarPlayerSide.Right ? "active" : null;
    }

    private void OnTaskbarSideLeftClick(object sender, RoutedEventArgs e)
        => UpdateTaskbarSide(TaskbarPlayerSide.Left);

    private void OnTaskbarSideRightClick(object sender, RoutedEventArgs e)
        => UpdateTaskbarSide(TaskbarPlayerSide.Right);

    private void UpdateTaskbarSide(TaskbarPlayerSide side)
    {
        _ = AppServices.Settings.UpdateAsync(s => s.TaskbarPlayer.Side == side
            ? s
            : s with { TaskbarPlayer = s.TaskbarPlayer with { Side = side } });
    }

    private void OnTaskbarLyricsChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = TaskbarLyricsCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.TaskbarPlayer.ShowLyrics == value
            ? s
            : s with { TaskbarPlayer = s.TaskbarPlayer with { ShowLyrics = value } });
    }

    private static void HighlightSwatchRow(StackPanel row, (string Key, string Color)[] palette, string current, Button? custom)
    {
        var normalized = current.ToLowerInvariant();
        if (custom != null)
        {
            try
            {
                custom.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(current));
            }
            catch
            {
            }
        }

        foreach (var child in row.Children)
        {
            if (child is not Button button)
            {
                continue;
            }

            var active = button.Tag is string tag
                ? tag == normalized
                : palette.All(item => item.Key != normalized);
            button.CommandParameter = active ? "active" : null;
        }
    }

    private void HighlightDesktopColor(string fontColor)
    {
        var normalized = fontColor.ToLowerInvariant();
        if (_desktopCustomColor != null)
        {
            try
            {
                _desktopCustomColor.Background = new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(fontColor));
            }
            catch
            {
            }
        }

        foreach (var child in DesktopColorRow.Children)
        {
            if (child is not Button button)
            {
                continue;
            }

            var active = button.Tag is string tag
                ? tag == normalized
                : DesktopColors.All(item => item.Key != normalized);
            button.CommandParameter = active ? "active" : null;
        }
    }

    private void BuildAccentSwatches()
    {
        var appearance = AppServices.Settings.Current.Appearance;
        foreach (var (accent, color, label) in AccentSwatches)
        {
            var button = MakeSwatch(color, "SwatchButtonStyle");
            button.Tag = accent;
            button.ToolTip = $"主题色 {label}";
            button.Click += (_, _) => UpdateAppearance(current => current with { Accent = accent });
            AccentRow.Children.Add(button);
        }

        var custom = MakeSwatch(appearance.CustomAccent, "CustomSwatchStyle");
        custom.ToolTip = "自定义主题色";
        custom.Click += OnAccentCustomClick;
        AccentRow.Children.Add(custom);
    }

    private void OnAccentCustomClick(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true };
        try
        {
            dialog.Color = System.Drawing.ColorTranslator.FromHtml(_draft.CustomAccent);
        }
        catch
        {
        }

        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
        {
            return;
        }

        var hex = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        UpdateAppearance(current => current with { Accent = AccentName.Custom, CustomAccent = hex });
    }

    private void HighlightAccent(AppearanceSettings appearance)
    {
        foreach (var child in AccentRow.Children)
        {
            if (child is not Button button)
            {
                continue;
            }

            var active = button.Tag is AccentName accent
                ? appearance.Accent == accent
                : appearance.Accent == AccentName.Custom;
            button.CommandParameter = active ? "active" : null;
            if (button.Tag is not AccentName)
            {
                try
                {
                    button.Background = new SolidColorBrush(
                        (Color)ColorConverter.ConvertFromString(appearance.CustomAccent));
                }
                catch
                {
                }
            }
        }
    }

    private static Button MakeSwatch(string colorHex, string styleKey)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colorHex));
        return new Button
        {
            Width = 24,
            Height = 24,
            Margin = new Thickness(0, 0, 12, 0),
            Background = brush,
            Style = (Style)Application.Current.FindResource(styleKey),
            Cursor = Cursors.Hand,
        };
    }

    private void OnPanelOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        UpdateAppearance(current => current with { PanelOpacity = e.NewValue });
    }

    private void OnRadiusChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        UpdateAppearance(current => current with { CornerRadius = Math.Round(e.NewValue) });
    }

    private void OnFontScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        UpdateAppearance(current => current with { FontScale = e.NewValue });
    }

    private void UpdateAppearance(Func<AppearanceSettings, AppearanceSettings> mutate)
    {
        var next = mutate(_draft);
        if (Equals(next, _draft))
        {
            return;
        }

        _draft = next;
        RefreshAppearance(_draft);
        _ = AppServices.Settings.UpdateAsync(s => s.Appearance.Equals(_draft) ? s : s with { Appearance = _draft });
    }

    private void RefreshAppearance(AppearanceSettings appearance)
    {
        _draft = appearance;
        _syncing = true;
        try
        {
            PanelOpacitySlider.Value = Math.Clamp(appearance.PanelOpacity, 0.55, 1);
            RadiusSlider.Value = Math.Clamp(appearance.CornerRadius, 0, 18);
            FontScaleSlider.Value = Math.Clamp(appearance.FontScale, 0.85, 1.2);
            PanelOpacityLabel.Text = $"{Math.Round(appearance.PanelOpacity * 100)}%";
            RadiusLabel.Text = $"{(int)Math.Round(appearance.CornerRadius)}px";
            FontScaleLabel.Text = $"{Math.Round(appearance.FontScale * 100)}%";
            HighlightAccent(appearance);
            HighlightThemeButtons(appearance.Theme);
            HighlightFontButtons(appearance.FontFamily);
            var showCustomFont = appearance.FontFamily == FontChoice.Custom && appearance.CustomFont.Length > 0;
            CustomFontHintText.Text = showCustomFont ? $"当前字体：{appearance.CustomFont}" : string.Empty;
            CustomFontHintText.Visibility = showCustomFont ? Visibility.Visible : Visibility.Collapsed;
            FontPickerPanel.Visibility = _systemFonts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_systemFonts.Count > 0)
            {
                var query = FontSearchBox.Text.Trim();
                if (!string.Equals(_renderedFontQuery, query, StringComparison.Ordinal)
                    || _renderedFontCount != _systemFonts.Count
                    || FontListPanel.Children.Count == 0)
                {
                    RefreshFontList(appearance.CustomFont);
                }
                else if (!string.Equals(_renderedCustomFont, appearance.CustomFont, StringComparison.Ordinal))
                {
                    UpdateFontListSelection(appearance.CustomFont);
                }
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void HighlightFontButtons(FontChoice choice)
    {
        FontSansButton.Tag = choice == FontChoice.Sans ? "active" : null;
        FontSerifButton.Tag = choice == FontChoice.Serif ? "active" : null;
        FontMonoButton.Tag = choice == FontChoice.Mono ? "active" : null;
        FontPickButton.Tag = choice == FontChoice.Custom ? "active" : null;
    }

    private void HighlightThemeButtons(ThemeMode theme)
    {
        ThemeLightButton.Tag = theme == ThemeMode.Light ? "active" : null;
        ThemeDarkButton.Tag = theme == ThemeMode.Dark ? "active" : null;
        ThemeSystemButton.Tag = theme == ThemeMode.System ? "active" : null;
    }

    private void OnThemeLightClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with { Theme = ThemeMode.Light });

    private void OnThemeDarkClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with { Theme = ThemeMode.Dark });

    private void OnThemeSystemClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with { Theme = ThemeMode.System });

    private void OnFontSansClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with { FontFamily = FontChoice.Sans });

    private void OnFontSerifClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with { FontFamily = FontChoice.Serif });

    private void OnFontMonoClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with { FontFamily = FontChoice.Mono });

    private void OnFontPickClick(object sender, RoutedEventArgs e) => LoadSystemFonts();

    private void LoadSystemFonts()
    {
        if (_systemFonts.Count == 0)
        {
            try
            {
                using var fonts = new InstalledFontCollection();
                _systemFonts = fonts.Families
                    .Select(family => family.Name)
                    .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch
            {
                _systemFonts = Array.Empty<string>();
            }

            if (_systemFonts.Count == 0)
            {
                FontErrorText.Text = "没有读到系统字体；可先使用内置字体方案。";
                FontErrorText.Visibility = Visibility.Visible;
                return;
            }
        }

        FontErrorText.Visibility = Visibility.Collapsed;
        RefreshAppearance(_draft);
    }

    private void OnFontSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_systemFonts.Count > 0)
        {
            RefreshFontList(_draft.CustomFont);
        }
    }

    private void RefreshFontList(string selected)
    {
        var query = FontSearchBox.Text.Trim();
        _renderedFontQuery = query;
        _renderedFontCount = _systemFonts.Count;
        _renderedCustomFont = selected;
        FontSearchHint.Text = $"搜索已安装字体（{_systemFonts.Count} 个）";
        FontSearchHint.Visibility = FontSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var families = query.Length == 0
            ? _systemFonts.ToArray()
            : _systemFonts.Where(name => name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        FontListPanel.Children.Clear();
        if (families.Length == 0)
        {
            var empty = new TextBlock
            {
                Text = "没有匹配的字体。",
                FontSize = 11,
                Margin = new Thickness(4),
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "Ink3Brush");
            FontListPanel.Children.Add(empty);
            return;
        }

        foreach (var name in families)
        {
            var fontName = name;
            var button = new Button
            {
                Content = fontName,
                Style = (Style)FindResource("FontListItemStyle"),
                CommandParameter = fontName == selected ? "active" : null,
                FontFamily = new FontFamily(fontName),
                Margin = new Thickness(0, 0, 0, 1),
            };
            button.Click += (_, _) =>
            {
                _draft = _draft with { FontFamily = FontChoice.Custom, CustomFont = fontName };
                _ = AppServices.Settings.UpdateAsync(s => s.Appearance.Equals(_draft)
                    ? s
                    : s with { Appearance = _draft });
            };
            FontListPanel.Children.Add(button);
        }
    }

    private void UpdateFontListSelection(string selected)
    {
        _renderedCustomFont = selected;
        foreach (var child in FontListPanel.Children)
        {
            if (child is Button button && button.Content is string fontName)
            {
                button.CommandParameter = string.Equals(fontName, selected, StringComparison.Ordinal) ? "active" : null;
            }
        }
    }

    private void OnResetAppearanceClick(object sender, RoutedEventArgs e)
        => UpdateAppearance(current => current with
        {
            Accent = AccentName.Red,
            PanelOpacity = 1,
            CornerRadius = 11,
            FontScale = 1,
            FontFamily = FontChoice.Sans,
            Theme = ThemeMode.Light,
        });

    private void BuildShortcutRows()
    {
        foreach (var action in Shortcuts.Actions)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150, GridUnitType.Pixel) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = Shortcuts.ActionLabels[action],
                VerticalAlignment = VerticalAlignment.Center,
            };
            var button = new Button
            {
                MinWidth = 150,
                Style = (Style)FindResource("GhostButton"),
                ToolTip = "点击后按下组合键；Esc 取消，Backspace 清除键位",
            };
            var hint = new TextBlock
            {
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            Grid.SetColumn(label, 0);
            Grid.SetColumn(button, 1);
            Grid.SetColumn(hint, 2);
            row.Children.Add(label);
            row.Children.Add(button);
            row.Children.Add(hint);
            var currentAction = action;
            button.Click += (_, _) => OnCaptureButtonClick(currentAction, button, hint);
            _shortcutControls[action] = (button, hint);
            ShortcutRows.Children.Add(row);
        }
    }

    private void RefreshShortcutLabels(ShortcutsSettings shortcuts)
    {
        foreach (var (action, controls) in _shortcutControls)
        {
            if (action == _recordingAction)
            {
                continue;
            }

            controls.Button.Content = Shortcuts.DescribeAccelerator(Shortcuts.ValueOf(shortcuts, action));
        }
    }

    private void OnCaptureButtonClick(string action, Button button, TextBlock hint)
    {
        hint.Text = string.Empty;
        if (_recordingAction == action)
        {
            EndCapture();
            return;
        }

        EndCapture();
        _recordingAction = action;
        _recordingButton = button;
        button.Content = "按下组合键…";
        button.PreviewKeyDown += OnCaptureKeyDown;
        button.LostKeyboardFocus += OnCaptureLostFocus;
        button.Focus();
    }

    private void OnCaptureLostFocus(object sender, KeyboardFocusChangedEventArgs e) => EndCapture();

    private void EndCapture()
    {
        if (_recordingAction == null || _recordingButton == null)
        {
            return;
        }

        var action = FindActionOf(_recordingButton);
        _recordingButton.PreviewKeyDown -= OnCaptureKeyDown;
        _recordingButton.LostKeyboardFocus -= OnCaptureLostFocus;
        _recordingAction = null;
        _recordingButton = null;
        if (action.Length > 0 && _shortcutControls.TryGetValue(action, out var controls))
        {
            controls.Hint.Text = string.Empty;
        }

        RefreshShortcutLabels(AppServices.Settings.Current.Shortcuts);
    }

    private string FindActionOf(Button button)
    {
        foreach (var (action, controls) in _shortcutControls)
        {
            if (ReferenceEquals(controls.Button, button))
            {
                return action;
            }
        }

        return string.Empty;
    }

    private void OnCaptureKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (_recordingAction == null)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            EndCapture();
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
        {
            return;
        }

        var modifiers = Keyboard.Modifiers;
        var hasModifier = (modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0;
        if (!hasModifier && key is Key.Back or Key.Delete)
        {
            var clearedAction = _recordingAction;
            UpdateShortcut(clearedAction, string.Empty);
            EndCapture();
            return;
        }

        var main = MainKeyOf(key);
        if (main == null)
        {
            ShowCaptureHint("这个按键不支持，请换一个组合。");
            return;
        }

        if (!hasModifier)
        {
            ShowCaptureHint("需要 Ctrl、Alt 或 Win 修饰键，避免影响其他软件打字。");
            return;
        }

        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Control");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Super");
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        parts.Add(main);
        var pickedAction = _recordingAction;
        UpdateShortcut(pickedAction, string.Join("+", parts));
        EndCapture();
    }

    private void ShowCaptureHint(string text)
    {
        if (_recordingAction != null && _shortcutControls.TryGetValue(_recordingAction, out var controls))
        {
            controls.Hint.Text = text;
        }
    }

    private static string? MainKeyOf(Key key)
    {
        return key switch
        {
            >= Key.A and <= Key.Z => key.ToString(),
            >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
            >= Key.NumPad0 and <= Key.NumPad9 => ((int)key - (int)Key.NumPad0).ToString(),
            >= Key.F1 and <= Key.F24 => key.ToString(),
            Key.Space => "Space",
            Key.Left => "Left",
            Key.Right => "Right",
            Key.Up => "Up",
            Key.Down => "Down",
            Key.Enter or Key.Return => "Enter",
            Key.Tab => "Tab",
            Key.Back => "Backspace",
            Key.Delete => "Delete",
            Key.Insert => "Insert",
            Key.Home => "Home",
            Key.End => "End",
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Add or Key.OemPlus => "Plus",
            Key.Subtract or Key.OemMinus => "Minus",
            _ => null,
        };
    }

    private void UpdateShortcut(string action, string value)
    {
        var current = AppServices.Settings.Current.Shortcuts;
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["play-pause"] = current.PlayPause,
            ["next"] = current.Next,
            ["previous"] = current.Previous,
            ["volume-up"] = current.VolumeUp,
            ["volume-down"] = current.VolumeDown,
            ["mute"] = current.Mute,
            ["like"] = current.Like,
        };
        values[action] = value;
        if (value.Length > 0)
        {
            foreach (var other in Shortcuts.Actions)
            {
                if (other != action && values[other] == value)
                {
                    values[other] = string.Empty;
                    _ctx?.Notice($"该组合键已从「{Shortcuts.ActionLabels[other]}」移除。");
                }
            }
        }

        _ = AppServices.Settings.UpdateAsync(s => s with
        {
            Shortcuts = new ShortcutsSettings(
                values["play-pause"],
                values["next"],
                values["previous"],
                values["volume-up"],
                values["volume-down"],
                values["mute"],
                values["like"]),
        });
    }

    private void OnResetShortcutsClick(object sender, RoutedEventArgs e)
    {
        var defaults = Shortcuts.DefaultShortcuts;
        _ = AppServices.Settings.UpdateAsync(s => s.Shortcuts.Equals(defaults)
            ? s
            : s with { Shortcuts = defaults });
    }

    private void RenderUpdateState(UpdateSnapshot snapshot)
    {
        UpdateStatusText.Text = snapshot.Message;
        var busy = snapshot.Status is UpdateStatus.Checking or UpdateStatus.Downloading;
        CheckUpdateButton.IsEnabled = !busy;
        CheckUpdateButton.Content = snapshot.Status == UpdateStatus.Checking ? "检查中…" : "检查更新";
        DownloadUpdateButton.Visibility = snapshot.Status == UpdateStatus.Available
            ? Visibility.Visible
            : Visibility.Collapsed;
        RestartUpdateButton.Visibility = snapshot.Status == UpdateStatus.ReadyToRestart
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateProgressBar.Visibility = snapshot.Status == UpdateStatus.Downloading
            ? Visibility.Visible
            : Visibility.Collapsed;
        UpdateProgressBar.Value = snapshot.ProgressPercent;
    }

    private async void OnCheckUpdateClick(object sender, RoutedEventArgs e)
    {
        await AppServices.Updates.CheckForUpdatesAsync(silent: false).ConfigureAwait(true);
    }

    private async void OnDownloadUpdateClick(object sender, RoutedEventArgs e)
    {
        await AppServices.Updates.DownloadUpdateAsync().ConfigureAwait(true);
    }

    private void OnRestartUpdateClick(object sender, RoutedEventArgs e)
    {
        var main = Window.GetWindow(this) as MainWindow;
        AppServices.Updates.ApplyAndRestart(() => main?.PrepareForUpdateRestart());
    }

    private void OnOpenReleasesClick(object sender, RoutedEventArgs e)
    {
        UpdateService.OpenReleasesPage();
    }

    private void OnAutoCheckUpdateChanged(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        var value = AutoCheckUpdateCheck.IsChecked == true;
        _ = AppServices.Settings.UpdateAsync(s => s.Update.AutoCheckOnStartup == value
            ? s
            : s with { Update = s.Update with { AutoCheckOnStartup = value } });
    }

    private async void OnSaveCustomFeedClick(object sender, RoutedEventArgs e)
    {
        var raw = CustomFeedBox.Text ?? string.Empty;
        if (!UpdateFeedPlanner.IsValidCustomFeedUrl(raw))
        {
            _ctx?.Notice("更新源格式无效，请填写 http(s):// 地址、本地目录路径，或留空使用默认 GitHub Releases。");
            return;
        }

        var cleaned = UpdateFeedPlanner.CleanCustomFeedUrl(raw);
        CustomFeedBox.Text = cleaned;
        await AppServices.Settings.UpdateAsync(s => s.Update.CustomFeedUrl == cleaned
            ? s
            : s with { Update = s.Update with { CustomFeedUrl = cleaned } }).ConfigureAwait(true);
        _ctx?.Notice(cleaned.Length == 0
            ? "已恢复默认更新源（GitHub Releases）。"
            : "已保存自定义更新源。");
    }

    private void OnQuitClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main)
        {
            main.QuitApplication();
        }
        else
        {
            Application.Current.Shutdown();
        }
    }
}
