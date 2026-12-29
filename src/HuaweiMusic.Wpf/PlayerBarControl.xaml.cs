using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

internal static class UiText
{
    public static string FormatDuration(double? seconds)
    {
        return seconds is { } value && double.IsFinite(value)
            ? $"{(int)Math.Floor(value / 60)}:{Math.Floor(value % 60):00}"
            : "—";
    }

    public static string FormatOffset(double seconds)
    {
        return $"{(seconds > 0 ? "+" : string.Empty)}{seconds.ToString("0.0")}s";
    }
}

public sealed class QualityOption
{
    public QualityOption(Quality quality, string? format)
    {
        Quality = quality;
        Format = format;
    }

    public Quality Quality { get; }

    public string? Format { get; }

    public string Label => Qualities.LabelOf(Quality);

    public string FormatText => Format ?? string.Empty;
}

public partial class PlayerBarControl : UserControl
{
    private static readonly PlaybackMode[] ModeOrder =
    {
        PlaybackMode.Sequential,
        PlaybackMode.RepeatAll,
        PlaybackMode.RepeatOne,
        PlaybackMode.Shuffle,
    };

    private bool _draggingPosition;
    private bool _syncing;
    private double _volume = 0.85;
    private double _lastAudibleVolume = 0.85;
    private Track? _track;
    private bool _favorite;
    private bool _fault;
    private string? _menuKey;
    private string? _modeMenuKey;

    public PlayerBarControl()
    {
        InitializeComponent();
    }

    public event Action? ToggleRequested;

    public event Action? PreviousRequested;

    public event Action? NextRequested;

    public event Action<double>? SeekRequested;

    public event Action<Quality>? QualityRequested;

    public event Action? QueueToggleRequested;

    public event Action? DesktopLyricsToggleRequested;

    public event Action? StageRequested;

    public event Action<bool>? FavoriteToggleRequested;

    public event Action<double>? VolumeRequested;

    public event Action? RetryRequested;

    public event Action<PlaybackMode>? ModeSelected;

    public bool QueueOpen { get; set; }

    public bool LyricsPanelOpen { get; set; }

    public void SetQueueVisible(bool visible)
    {
        QueueButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetDesktopLyricsEnabled(bool enabled)
    {
        DesktopLyricsButton.Tag = enabled ? "active" : null;
        DesktopLyricsButton.ToolTip = enabled ? "关闭桌面歌词" : "打开桌面歌词";
    }

    public void SetFault(bool hasFault)
    {
        _fault = hasFault;
        RetryButton.Visibility = hasFault ? Visibility.Visible : Visibility.Collapsed;
        if (hasFault)
        {
            SubtitleText.Text = "播放失败，可重试";
        }
    }

    private static Brush BrushOf(string key)
    {
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public void Update(PlaybackSnapshot snapshot, AppSettings settings, bool? favorite)
    {
        _syncing = true;
        try
        {
            _track = snapshot.Track;
            _favorite = favorite == true;
            Cover.SourceUrl = snapshot.Track?.CoverUrl;
            CoverButton.IsEnabled = snapshot.Track != null;
            CoverButton.ToolTip = snapshot.Track != null ? "打开播放详情页" : "尚未选择歌曲";
            TitleText.Text = snapshot.Track?.Title ?? "尚未选择歌曲";
            var artists = snapshot.Track == null
                ? null
                : string.Join(" / ", snapshot.Track.Artists.Select(artist => artist.Name));
            SubtitleText.Text = _fault
                ? "播放失败，可重试"
                : snapshot.Buffering
                    ? "正在缓冲…"
                    : snapshot.Playing
                        ? "正在播放"
                        : snapshot.Track != null
                            ? artists is { Length: > 0 } ? artists : "未知艺人"
                            : "选择一首歌开始播放";
            if (!_fault && snapshot.ActualQuality is { } actual)
            {
                SubtitleText.Text += $" · {Qualities.LabelOf(actual)}";
            }

            FavoriteButton.IsEnabled = snapshot.Track != null;
            FavoriteOn.Visibility = _favorite ? Visibility.Visible : Visibility.Collapsed;
            FavoriteOff.Visibility = _favorite ? Visibility.Collapsed : Visibility.Visible;
            FavoriteButton.ToolTip = _favorite ? "取消收藏当前歌曲" : "收藏当前歌曲";

            var disabled = snapshot.Queue.Count == 0;
            PreviousButton.IsEnabled = !disabled;
            NextButton.IsEnabled = !disabled;
            ModeButton.IsEnabled = !disabled;
            PlayGlyph.Visibility = snapshot.Playing ? Visibility.Collapsed : Visibility.Visible;
            PauseGlyph.Visibility = snapshot.Playing ? Visibility.Visible : Visibility.Collapsed;
            PlayButton.ToolTip = snapshot.Playing ? "暂停" : "播放";
            var mode = PlaybackModeMath.FromSettings(settings.Shuffle, settings.RepeatMode);
            ModeButton.Foreground = mode == PlaybackMode.Sequential
                ? BrushOf("Ink3Brush")
                : BrushOf("AccentBrush");
            ModeButton.ToolTip = PlaybackModeMath.LabelOf(mode);
            ModeGlyph.Text = mode switch
            {
                PlaybackMode.Shuffle => "\uE8B1",
                PlaybackMode.RepeatOne => "\uE8ED",
                _ => "\uE8EE",
            };
            UpdateModeMenu(mode);

            var duration = snapshot.DurationSeconds;
            var seekMax = duration > 0 ? duration : 1;
            PositionSlider.Maximum = seekMax;
            if (!_draggingPosition)
            {
                PositionSlider.Value = Math.Clamp(snapshot.PositionSeconds, 0, seekMax);
                PositionText.Text = UiText.FormatDuration(Math.Min(snapshot.PositionSeconds, seekMax));
            }
            else
            {
                PositionText.Text = UiText.FormatDuration(PositionSlider.Value);
            }

            DurationText.Text = UiText.FormatDuration(duration > 0 ? duration : null);
            PositionSlider.IsEnabled = duration > 0;

            UpdateQualityMenu(snapshot.Track, snapshot.ActualQuality ?? settings.Quality);
            SetDesktopLyricsEnabled(settings.DesktopLyrics.Enabled);

            QueueButton.Content = $"队列 {snapshot.Queue.Count}";
            QueueButton.IsEnabled = snapshot.Queue.Count > 0;
            QueueButton.Tag = QueueOpen ? "active" : null;

            if (Math.Abs(VolumeSlider.Value - settings.Volume) > 0.001)
            {
                VolumeSlider.Value = settings.Volume;
            }

            _volume = VolumeSlider.Value;
            if (_volume > 0)
            {
                _lastAudibleVolume = _volume;
            }

            VolumeGlyph.Text = settings.Volume > 0 ? "\uE767" : "\uE74F";
            MuteButton.ToolTip = settings.Volume > 0 ? "静音" : "取消静音";
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateQualityMenu(Track? track, Quality shown)
    {
        QualityButton.IsEnabled = track != null;
        QualityButton.Content = Qualities.LabelOf(shown);
        var options = (track?.Qualities ?? Array.Empty<TrackQualityInfo>())
            .Select(info => new QualityOption(info.Quality, info.Format))
            .ToList();
        if (options.Count == 0)
        {
            options = Qualities.Order.Select(quality => new QualityOption(quality, null)).ToList();
        }

        var key = $"{track?.Id}|{shown}|{string.Join(',', options.Select(option => option.Quality + option.FormatText))}";
        if (key == _menuKey)
        {
            return;
        }

        _menuKey = key;
        QualityMenuHost.Children.Clear();
        foreach (var option in options)
        {
            QualityMenuHost.Children.Add(BuildQualityItem(option, option.Quality == shown));
        }
    }

    private FrameworkElement BuildQualityItem(QualityOption option, bool active)
    {
        var button = new Button { Style = (Style)FindResource("QualityItemStyle") };
        var dock = new DockPanel { LastChildFill = false };
        var label = new TextBlock { Text = option.Label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        if (active)
        {
            label.SetResourceReference(TextBlock.ForegroundProperty, "AccentDeepBrush");
        }

        dock.Children.Add(label);
        if (option.FormatText.Length > 0)
        {
            var format = new TextBlock { Text = option.FormatText, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            format.SetResourceReference(TextBlock.ForegroundProperty, "Ink3Brush");
            dock.Children.Add(format);
        }

        if (active)
        {
            var check = new TextBlock { Text = "✓", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            check.SetResourceReference(TextBlock.ForegroundProperty, "AccentDeepBrush");
            DockPanel.SetDock(check, Dock.Right);
            dock.Children.Add(check);
        }

        button.Content = dock;
        var quality = option.Quality;
        button.Click += (_, _) =>
        {
            QualityPopup.IsOpen = false;
            QualityRequested?.Invoke(quality);
        };
        return button;
    }

    private void OnQualityButtonClick(object sender, RoutedEventArgs e)
    {
        if (_track == null)
        {
            return;
        }

        QualityPopup.IsOpen = !QualityPopup.IsOpen;
    }

    private void OnQualityPopupOpened(object sender, EventArgs e)
    {
        if (QualityPopup.Child is FrameworkElement child)
        {
            child.UpdateLayout();
            QualityPopup.HorizontalOffset = QualityButton.ActualWidth - child.ActualWidth;
            QualityPopup.VerticalOffset = -6;
        }
    }

    private void OnToggleClick(object sender, RoutedEventArgs e)
    {
        ToggleRequested?.Invoke();
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e)
    {
        PreviousRequested?.Invoke();
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        NextRequested?.Invoke();
    }

    private void OnRetryClick(object sender, RoutedEventArgs e)
    {
        RetryRequested?.Invoke();
    }

    private void OnModeButtonClick(object sender, RoutedEventArgs e)
    {
        if (_track == null)
        {
            return;
        }

        ModePopup.IsOpen = !ModePopup.IsOpen;
    }

    private void OnModePopupOpened(object sender, EventArgs e)
    {
        if (ModePopup.Child is FrameworkElement child)
        {
            child.UpdateLayout();
            ModePopup.HorizontalOffset = ModeButton.ActualWidth - child.ActualWidth;
            ModePopup.VerticalOffset = -6;
        }
    }

    private void UpdateModeMenu(PlaybackMode mode)
    {
        var key = mode.ToString();
        if (key == _modeMenuKey)
        {
            return;
        }

        _modeMenuKey = key;
        ModeMenuHost.Children.Clear();
        foreach (var option in ModeOrder)
        {
            ModeMenuHost.Children.Add(BuildModeItem(option, option == mode));
        }
    }

    private FrameworkElement BuildModeItem(PlaybackMode mode, bool active)
    {
        var button = new Button { Style = (Style)FindResource("QualityItemStyle") };
        var dock = new DockPanel { LastChildFill = false };
        var glyph = new TextBlock
        {
            Text = ModeGlyphOf(mode),
            FontFamily = TryFindResource("IconFont") as FontFamily ?? new FontFamily("Segoe MDL2 Assets"),
            FontSize = 14,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 9, 0),
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, active ? "AccentDeepBrush" : "Ink3Brush");
        dock.Children.Add(glyph);

        var label = new TextBlock
        {
            Text = PlaybackModeMath.LabelOf(mode),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (active)
        {
            label.SetResourceReference(TextBlock.ForegroundProperty, "AccentDeepBrush");
        }

        dock.Children.Add(label);
        if (active)
        {
            var check = new TextBlock { Text = "✓", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            check.SetResourceReference(TextBlock.ForegroundProperty, "AccentDeepBrush");
            DockPanel.SetDock(check, Dock.Right);
            dock.Children.Add(check);
        }

        button.Content = dock;
        button.Click += (_, _) =>
        {
            ModePopup.IsOpen = false;
            ModeSelected?.Invoke(mode);
        };
        return button;
    }

    private static string ModeGlyphOf(PlaybackMode mode)
    {
        return mode switch
        {
            PlaybackMode.Shuffle => "\uE8B1",
            PlaybackMode.RepeatOne => "\uE8ED",
            _ => "\uE8EE",
        };
    }

    private void OnQueueClick(object sender, RoutedEventArgs e)
    {
        QueueToggleRequested?.Invoke();
    }

    private void OnDesktopLyricsClick(object sender, RoutedEventArgs e)
    {
        DesktopLyricsToggleRequested?.Invoke();
    }

    private void OnStageClick(object sender, RoutedEventArgs e)
    {
        StageRequested?.Invoke();
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (_track != null)
        {
            FavoriteToggleRequested?.Invoke(!_favorite);
        }
    }

    private void OnMuteClick(object sender, RoutedEventArgs e)
    {
        MuteRequested?.Invoke();
    }

    public event Action? MuteRequested;

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing)
        {
            return;
        }

        _volume = e.NewValue;
        if (_volume > 0)
        {
            _lastAudibleVolume = _volume;
        }

        VolumeGlyph.Text = _volume > 0 ? "\uE767" : "\uE74F";
        MuteButton.ToolTip = _volume > 0 ? "静音" : "取消静音";
        VolumeRequested?.Invoke(e.NewValue);
    }

    private void OnPositionDragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e)
    {
        _draggingPosition = true;
    }

    private void OnPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || !PositionSlider.IsEnabled)
        {
            return;
        }

        PositionText.Text = UiText.FormatDuration(PositionSlider.Value);
        if (_draggingPosition)
        {
            return;
        }

        SeekRequested?.Invoke(PositionSlider.Value);
    }

    private void OnPositionDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_draggingPosition)
        {
            return;
        }

        _draggingPosition = false;
        PositionText.Text = UiText.FormatDuration(PositionSlider.Value);
        SeekRequested?.Invoke(PositionSlider.Value);
    }
}
