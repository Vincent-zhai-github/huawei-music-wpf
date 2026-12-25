using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class TrayMenuWindow : Window
{
    private readonly Action _showWindow;
    private readonly Action<string> _playerCommand;
    private readonly Action _settingsRequested;
    private readonly Action _quit;

    public TrayMenuWindow(Action showWindow, Action<string> playerCommand, Action settingsRequested, Action quit)
    {
        InitializeComponent();
        _showWindow = showWindow;
        _playerCommand = playerCommand;
        _settingsRequested = settingsRequested;
        _quit = quit;
        AppServices.Playback.SnapshotChanged += OnSnapshotChanged;
    }

    public void OpenAtCursor()
    {
        Refresh(AppServices.Playback.Snapshot());
        if (ActualWidth > 0 && ActualHeight > 0)
        {
            PositionAtCursor();
            Show();
        }
        else
        {
            Left = -32000;
            Top = -32000;
            Show();
            UpdateLayout();
            PositionAtCursor();
        }

        Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        AppServices.Playback.SnapshotChanged -= OnSnapshotChanged;
        base.OnClosed(e);
    }

    private void OnSnapshotChanged(PlaybackSnapshot snapshot)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible)
            {
                Refresh(snapshot);
            }
        });
    }

    private void PositionAtCursor()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var cursor = System.Windows.Forms.Cursor.Position;
        var area = SystemParameters.WorkArea;
        Left = Math.Clamp(cursor.X / dpi.DpiScaleX - ActualWidth, area.Left,
            Math.Max(area.Left, area.Right - ActualWidth));
        Top = Math.Clamp(cursor.Y / dpi.DpiScaleY - ActualHeight, area.Top,
            Math.Max(area.Top, area.Bottom - ActualHeight));
    }

    private void Refresh(PlaybackSnapshot snapshot)
    {
        var track = snapshot.Track;
        if (track != null)
        {
            TrackTitle.Text = track.Title;
            TrackArtist.Text = string.Join(" / ", track.Artists.Select(a => a.Name));
            Cover.SourceUrl = track.CoverUrl;
        }
        else
        {
            TrackTitle.Text = "尚未选择歌曲";
            TrackArtist.Text = "选择一首歌开始播放";
            Cover.SourceUrl = null;
        }

        PlayGlyph.Visibility = snapshot.Playing ? Visibility.Collapsed : Visibility.Visible;
        PauseGlyph.Visibility = snapshot.Playing ? Visibility.Visible : Visibility.Collapsed;
        PlayPauseButton.ToolTip = snapshot.Playing ? "暂停" : "播放";
        DesktopLyricsButton.Tag = AppServices.Settings.Current.DesktopLyrics.Enabled ? true : null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
        }
    }

    private void OnDeactivated(object sender, EventArgs e) => Hide();

    private void OnShowWindowClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _showWindow();
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        _playerCommand("play-pause");
    }

    private void OnPreviousClick(object sender, RoutedEventArgs e)
    {
        _playerCommand("previous");
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        _playerCommand("next");
    }

    private void OnDesktopLyricsClick(object sender, RoutedEventArgs e)
    {
        var enabled = !AppServices.Settings.Current.DesktopLyrics.Enabled;
        _ = AppServices.Settings.UpdateAsync(s => s.DesktopLyrics.Enabled == enabled
            ? s
            : s with { DesktopLyrics = s.DesktopLyrics with { Enabled = enabled } });
        Refresh(AppServices.Playback.Snapshot());
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _settingsRequested();
    }

    private void OnQuitClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _quit();
    }
}
