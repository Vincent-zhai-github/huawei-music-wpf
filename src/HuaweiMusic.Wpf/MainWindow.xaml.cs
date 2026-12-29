using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using HuaweiMusic.Core;
using Microsoft.Win32;

namespace HuaweiMusic.Wpf;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _tickTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private PlaybackSnapshot? _snapshot;
    private IReadOnlyList<Track>? _lastQueue;
    private IReadOnlyList<int>? _lastOrder;
    private int _lastCursor = -1;
    private string? _lastCurrentId;
    private string? _autoCheckedTrackId;
    private string? _lyricsTrackId;
    private string? _lastDesktopKey;
    private string? _lastSecurityNotice;
    private bool _lastThirdPartyLyrics = AppServices.Settings.Current.ThirdPartyLyrics;
    private bool _queueOpen;
    private bool _stageOpen;
    private bool _stageFullscreen;
    private bool _togglingFullscreen;
    private WindowState _preFullscreenState = WindowState.Normal;
    private bool _lyricsPanelOpen;
    private bool _quitting;
    private TrayController? _tray;
    private GlobalShortcutHost? _shortcuts;
    private DesktopLyricsController? _desktopLyrics;
    private TrayMenuWindow? _trayMenu;
    private TaskbarPlayerWindow? _taskbarPlayer;
    private bool _systemAttached;
    private readonly uint _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
    private DispatcherTimer? _downloadHideTimer;
    private bool _restoreMaximized;

    private const double NormalCorner = 18;
    private static readonly Thickness NormalRootMargin = new(16, 14, 16, 20);
    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmDisplayChange = 0x007E;
    private const uint WmSysCommand = 0x0112;
    private const int ScSize = 0xF000;
    private const uint MonitorDefaultToNearest = 2;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closing += OnClosing;
        StateChanged += (_, _) => ApplyWindowShellState();
    }

    private AppContext Ctx { get; } = new();

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        WindowRootClip.SizeChanged += (_, _) => UpdateClip();
        UpdateClip();
        AttachSystem();
        AttachPages();
        AttachContext();
        AttachPlayback();
        AttachPlayerBar();
        AttachQueuePanel();
        AttachLyricsPanel();
        AttachStage();
        _tickTimer.Tick += (_, _) => AppServices.Playback.Tick();
        _tickTimer.Start();
        ApplySettings(AppServices.Settings.Current);
        await AppServices.Auth.RestoreAsync().ConfigureAwait(true);
        RefreshStatusFoot();
        await AppServices.Playback.InitializeAsync().ConfigureAwait(true);
        var authenticated = AppServices.Auth.CurrentSession != null;
        if (authenticated)
        {
            await Ctx.LoadLocalHistoryAsync().ConfigureAwait(true);
            _ = HydrateAccountProfileAsync();
        }
        else
        {
            await Ctx.ClearPersonalStateAsync().ConfigureAwait(true);
        }

        FavoritesView.ResetAccount(authenticated);
        PlaylistsView.ResetAccount(false);
        if (authenticated && AppServices.Playback.IsPrivateFm)
        {
            var restored = AppServices.Playback.Snapshot();
            if (restored.Queue.Count > 0)
            {
                ListenNowView.RestoreFmSession(restored.Queue);
                Ctx.Navigate(new AppView(AppViewKind.ListenNow));
                AppServices.Playback.Toggle();
            }
            else
            {
                ApplyView(Ctx.View);
            }
        }
        else
        {
            ApplyView(Ctx.View);
        }
        _ = CheckUpdatesOnStartupAsync();
    }

    private async Task CheckUpdatesOnStartupAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5)).ConfigureAwait(true);
            if (_quitting || !AppServices.Settings.Current.Update.AutoCheckOnStartup)
            {
                return;
            }

            var snapshot = await AppServices.Updates.CheckForUpdatesAsync(silent: true).ConfigureAwait(true);
            if (!_quitting && snapshot.Status == UpdateStatus.Available && !string.IsNullOrWhiteSpace(snapshot.AvailableVersion))
            {
                Ctx.Notice($"发现新版本 v{snapshot.AvailableVersion}，可前往「设置 → 关于」更新。");
            }
        }
        catch
        {
        }
    }

    public void PrepareForUpdateRestart()
    {
        _quitting = true;
        CleanupBeforeExit();
    }

    public void QuitApplication()
    {
        _quitting = true;
        Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_quitting && AppServices.Settings.Current.CloseBehavior == CloseBehavior.Tray && _tray != null)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _quitting = true;
        CleanupBeforeExit();
    }

    private void CleanupBeforeExit()
    {
        if (AppServices.Auth.LoginInProgress)
        {
            AppServices.Auth.CancelLogin();
        }

        foreach (Window window in Application.Current.Windows)
        {
            if (window is LoginWindow login)
            {
                login.Close();
            }
        }

        _tickTimer.Stop();
        _shortcuts?.Dispose();
        _shortcuts = null;
        _tray?.Dispose();
        _tray = null;
        _trayMenu?.Close();
        _trayMenu = null;
        _desktopLyrics?.Destroy();
        _desktopLyrics = null;
        _taskbarPlayer?.Close();
        _taskbarPlayer = null;
        AppServices.Playback.FlushAsync().Wait(TimeSpan.FromSeconds(2));
        AppServices.Playback.Dispose();
        try
        {
            AppServices.Download.Manager.LastPersist.Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
        }

        AppServices.Download.Dispose();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
            _shortcuts = new GlobalShortcutHost();
            _shortcuts.Attach(source);
            _shortcuts.ActionTriggered += action => Dispatcher.BeginInvoke(() => RunPlayerCommand(action));
            _shortcuts.Apply(AppServices.Settings.Current.Shortcuts);
        }

        _tray = new TrayController();
        _tray.Initialize();
        _tray.ShowRequested += ShowWindow;
        _tray.MenuRequested += () => Dispatcher.BeginInvoke(OpenTrayMenu);
        SingleInstance.ShowRequested += () => Dispatcher.BeginInvoke(ShowWindow);
    }

    private void ShowWindow()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = _restoreMaximized ? WindowState.Maximized : WindowState.Normal;
        }

        Show();
        Activate();
    }

    private void OpenTrayMenu()
    {
        _trayMenu ??= new TrayMenuWindow(
            ShowWindow,
            action => RunPlayerCommand(action),
            () =>
            {
                ShowWindow();
                Ctx.Navigate(new AppView(AppViewKind.Settings));
            },
            QuitApplication);
        _trayMenu.OpenAtCursor();
    }

    private void AttachSystem()
    {
        _systemAttached = true;
        _desktopLyrics = new DesktopLyricsController(AppServices.Settings)
        {
            LivePosition = () => AppServices.Playback.SamplePosition(),
        };
        CreateTaskbarPlayer();
        AppServices.Settings.Changed += OnSettingsChanged;
        AppServices.Auth.SessionChanged += OnAuthStateChanged;
        AppServices.Auth.ProfileChanged += OnAuthStateChanged;
    }

    private void OnAuthStateChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (!_quitting)
            {
                RefreshStatusFoot();
            }
        });
    }

    private void CreateTaskbarPlayer()
    {
        if (_quitting)
        {
            return;
        }

        var window = new TaskbarPlayerWindow();
        window.ToggleRequested += () => AppServices.Playback.Toggle();
        window.PreviousRequested += () => AppServices.Playback.GoPrevious();
        window.NextRequested += () => AppServices.Playback.GoNext();
        window.OpenRequested += ShowWindow;
        window.CardWidthResized += width => _ = AppServices.Settings.UpdateAsync(s =>
            Math.Abs(s.TaskbarPlayer.CardWidth - width) < 0.5
                ? s
                : s with { TaskbarPlayer = s.TaskbarPlayer with { CardWidth = width } });
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_taskbarPlayer, window))
            {
                _taskbarPlayer = null;
            }
        };
        _taskbarPlayer = window;
    }

    private void RecoverTaskbarPlayer()
    {
        if (_quitting || !_systemAttached)
        {
            return;
        }

        if (_taskbarPlayer == null || _taskbarPlayer.IsClosed)
        {
            CreateTaskbarPlayer();
            UpdateTaskbarPlayer();
            PushTaskbarLyrics();
        }
        else
        {
            _taskbarPlayer.Reattach();
        }
    }

    private void ApplySettings(AppSettings settings)
    {
        _desktopLyrics?.Apply(settings.DesktopLyrics);
        PlayerBar.SetDesktopLyricsEnabled(settings.DesktopLyrics.Enabled);
        _shortcuts?.Apply(settings.Shortcuts);
        ApplyStartup(settings.LaunchOnStartup);
        UpdateTaskbarPlayer();
    }

    private void ApplyStartup(bool enabled)
    {
        var error = StartupLauncher.Apply(enabled);
        if (error != null)
        {
            NoticeDialog.EnqueueInfo("开机自启动", error);
        }
    }

    private void UpdateTaskbarPlayer()
    {
        if (!_systemAttached || _quitting)
        {
            return;
        }

        if (_taskbarPlayer == null || _taskbarPlayer.IsClosed)
        {
            CreateTaskbarPlayer();
        }

        if (_taskbarPlayer == null)
        {
            return;
        }

        var settings = AppServices.Settings.Current;
        var snapshot = _snapshot ?? AppServices.Playback.Snapshot();
        _taskbarPlayer.Update(snapshot);
        _taskbarPlayer.ApplyAppearance(settings.TaskbarPlayer, settings.Appearance.CornerRadius);
        _taskbarPlayer.SetShown(settings.TaskbarMediaControls && snapshot.Track != null);
    }

    private void OnSettingsChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (_quitting)
            {
                return;
            }

            var settings = AppServices.Settings.Current;
            _desktopLyrics?.Apply(settings.DesktopLyrics);
            PlayerBar.SetDesktopLyricsEnabled(settings.DesktopLyrics.Enabled);
            _shortcuts?.Apply(settings.Shortcuts);
            ApplyStartup(settings.LaunchOnStartup);
            UpdateTaskbarPlayer();
            RefreshFavoriteSurfaces();
            if (settings.ThirdPartyLyrics != _lastThirdPartyLyrics)
            {
                _lastThirdPartyLyrics = settings.ThirdPartyLyrics;
                _lyricsTrackId = null;
            }

            if (LyricsSurfaceOpen)
            {
                var snapshot = _snapshot ?? AppServices.Playback.Snapshot();
                EnsureLyricsForSnapshot(snapshot);
                if (settings.DesktopLyrics.Enabled)
                {
                    PushDesktopLyrics(Ctx.Lyrics, snapshot);
                }
            }
        });
    }

    private void AttachPages()
    {
        HallView.Attach(Ctx);
        ListenNowView.Attach(Ctx);
        ListenNowView.FmActiveChanged += OnListenNowActiveChanged;
        DailyRecommendView.Attach(Ctx);
        FavoritesView.Attach(Ctx);
        PlaylistsView.Attach(Ctx);
        PlaylistDetailView.Attach(Ctx);
        SearchView.Attach(Ctx);
        HistoryView.Attach(Ctx);
        DownloadsView.Attach(Ctx);
        AlbumView.Attach(Ctx);
        ArtistView.Attach(Ctx);
        SettingsView.Attach(Ctx);
    }

    private void AttachContext()
    {
        Ctx.NoticePosted += text => Dispatcher.BeginInvoke(() => EnqueueNoticeWithLoginAction("提示", text));
        Ctx.ViewChanged += view => Dispatcher.BeginInvoke(() => ApplyView(view));
        Ctx.FavoriteChanged += () => Dispatcher.BeginInvoke(RefreshFavoriteSurfaces);
        Ctx.LyricsChanged += state => Dispatcher.BeginInvoke(() => ApplyLyricsState(state));
        Ctx.Download.Changed += tasks => Dispatcher.BeginInvoke(() => OnDownloadChanged(tasks));
        Ctx.Download.TaskFailed += task => Dispatcher.BeginInvoke(() =>
            NoticeDialog.EnqueueInfo("下载失败", $"「{task.Title}」下载失败：{task.Error ?? "未知原因"}。"));
        DownloadFlyoutView.CancelRequested += id => Ctx.Download.Cancel(id);
        DownloadFlyoutView.RetryRequested += id => Ctx.Download.Retry(id);
        DownloadFlyoutView.OpenFileRequested += path => ShowInExplorer(path);
        DownloadFlyoutView.OpenDirectoryRequested += () =>
            OpenInExplorer(Ctx.Settings.Current.Download.Directory);
        DownloadFlyoutView.ClearRequested += () => Ctx.Download.ClearFinished();
        DownloadFlyoutView.OpenPageRequested += () =>
        {
            DownloadFlyout.IsOpen = false;
            Ctx.Navigate(new AppView(AppViewKind.Downloads));
        };
        DownloadsView.CancelRequested += id => Ctx.Download.Cancel(id);
        DownloadsView.RetryRequested += id => Ctx.Download.Retry(id);
        DownloadsView.OpenFileRequested += path => ShowInExplorer(path);
        DownloadsView.OpenDirectoryRequested += () =>
            OpenInExplorer(Ctx.Settings.Current.Download.Directory);
        DownloadsView.ClearRequested += () => Ctx.Download.ClearFinished();
        DownloadsView.RemoveRequested += (id, deleteFile) =>
        {
            if (Ctx.Download.RemoveFinished(id, deleteFile))
            {
                Ctx.Notice(deleteFile ? "已删除下载记录与音频文件。" : "已删除下载记录。");
            }
        };
        OnDownloadChanged(Ctx.Download.Snapshot());
    }

    private void OnDownloadChanged(IReadOnlyList<DownloadTask> tasks)
    {
        var downloading = tasks.FirstOrDefault(task => task.State == DownloadTaskState.Downloading);
        var active = downloading != null
            || tasks.Any(task => task.State is DownloadTaskState.Queued or DownloadTaskState.Resolving);
        if (active)
        {
            _downloadHideTimer?.Stop();
            DownloadButton.Visibility = Visibility.Visible;
            DownloadProgressText.Text = downloading != null
                ? $"{(int)Math.Round(downloading.Progress * 100)}%"
                : string.Empty;
        }
        else if (tasks.Count == 0)
        {
            _downloadHideTimer?.Stop();
            DownloadButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            StartDownloadHideTimer();
        }

        DownloadsView.Render(tasks);
        if (DownloadFlyout.IsOpen)
        {
            DownloadFlyoutView.Render(tasks);
        }
    }

    private void StartDownloadHideTimer()
    {
        DownloadButton.Visibility = Visibility.Visible;
        DownloadProgressText.Text = string.Empty;
        if (_downloadHideTimer == null)
        {
            _downloadHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _downloadHideTimer.Tick += (_, _) =>
            {
                _downloadHideTimer.Stop();
                DownloadButton.Visibility = Visibility.Collapsed;
            };
        }

        _downloadHideTimer.Stop();
        _downloadHideTimer.Start();
    }

    private void OnDownloadButtonClick(object sender, RoutedEventArgs e)
    {
        if (DownloadFlyout.IsOpen)
        {
            DownloadFlyout.IsOpen = false;
            return;
        }

        DownloadFlyoutView.Render(Ctx.Download.Snapshot());
        DownloadFlyout.IsOpen = true;
    }

    private void ShowInExplorer(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch
        {
            NoticeDialog.EnqueueInfo("无法打开文件夹", "未能定位到该文件，可能已被移动或系统限制访问。");
        }
    }

    private void OpenInExplorer(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch
        {
            NoticeDialog.EnqueueInfo("无法打开文件夹", "未能打开目标目录，请检查目录是否存在或权限设置。");
        }
    }

    private void AttachPlayback()
    {
        AppServices.Playback.ErrorPosted += text =>
            Dispatcher.BeginInvoke(() => EnqueueNoticeWithLoginAction("播放提示", text));
        AppServices.Playback.SnapshotChanged += snapshot =>
            Dispatcher.BeginInvoke(() => ApplySnapshot(snapshot));
        AppServices.Playback.PlaybackStarted += track =>
            Dispatcher.BeginInvoke(() => _ = Ctx.RecordLocalHistoryAsync(track));
        AppServices.Playback.FaultChanged += hasFault =>
            Dispatcher.BeginInvoke(() => PlayerBar.SetFault(hasFault));
    }

    private void AttachPlayerBar()
    {
        PlayerBar.ToggleRequested += () => AppServices.Playback.Toggle();
        PlayerBar.PreviousRequested += () => AppServices.Playback.GoPrevious();
        PlayerBar.NextRequested += () => AppServices.Playback.GoNext();
        PlayerBar.SeekRequested += value => AppServices.Playback.Seek(value);
        PlayerBar.QualityRequested += quality => _ = AppServices.Playback.ChangeQualityAsync(quality);
        PlayerBar.ModeSelected += mode => _ = AppServices.Playback.SetPlaybackModeAsync(mode);
        PlayerBar.VolumeRequested += value => _ = AppServices.Playback.SetVolumeAsync(value);
        PlayerBar.QueueToggleRequested += ToggleQueue;
        PlayerBar.DesktopLyricsToggleRequested += ToggleDesktopLyrics;
        PlayerBar.StageRequested += OpenStage;
        PlayerBar.MuteRequested += () => _ = AppServices.Playback.ToggleMuteAsync();
        PlayerBar.RetryRequested += () => AppServices.Playback.RetryCurrent();
        PlayerBar.FavoriteToggleRequested += favorite =>
        {
            var track = _snapshot?.Track;
            if (track != null)
            {
                _ = Ctx.ToggleFavoriteAsync(track, favorite);
            }
        };
    }

    private void AttachLyricsPanel()
    {
        LyricsPanel.LivePosition = () => AppServices.Playback.SamplePosition();
        LyricsPanel.SeekToLyricRequested += SeekToLyric;
        LyricsPanel.OffsetStepRequested += delta => StepLyricOffset(delta);
        LyricsPanel.StageRequested += () =>
        {
            CloseLyricsPanel();
            OpenStage();
        };
        LyricsPanel.ImportRequested += () => _ = ImportLyricAsync();
        LyricsPanel.RemoveLocalRequested += () => _ = RemoveLyricAsync();
        LyricsPanel.CloseRequested += CloseLyricsPanel;
    }

    private void AttachQueuePanel()
    {
        QueuePanel.SelectRequested += queueIndex =>
            _ = AppServices.Playback.SelectQueueIndexAsync(queueIndex);
        QueuePanel.RemoveRequested += queueIndex =>
            _ = AppServices.Playback.RemoveFromQueueAsync(queueIndex);
        QueuePanel.ClearUpcomingRequested += () =>
            _ = AppServices.Playback.ClearUpcomingAsync();
        QueuePanel.CloseRequested += CloseQueue;
    }

    private void AttachStage()
    {
        Stage.LivePosition = () => AppServices.Playback.SamplePosition();
        Stage.CloseRequested += CloseStage;
        Stage.FullscreenToggleRequested += ToggleStageFullscreen;
        Stage.ToggleRequested += () => AppServices.Playback.Toggle();
        Stage.PreviousRequested += () => AppServices.Playback.GoPrevious();
        Stage.NextRequested += () => AppServices.Playback.GoNext();
        Stage.SeekRequested += value => AppServices.Playback.Seek(value);
        Stage.OffsetStepRequested += delta => StepLyricOffset(delta);
        Stage.SeekToLyricRequested += SeekToLyric;
    }

    private void ApplySnapshot(PlaybackSnapshot snapshot)
    {
        _snapshot = snapshot;
        PlayerBar.QueueOpen = _queueOpen;
        PlayerBar.LyricsPanelOpen = _lyricsPanelOpen;
        PlayerBar.Update(
            snapshot,
            AppServices.Playback.Settings,
            snapshot.Track == null ? null : Ctx.FavoriteOf(snapshot.Track.Id));
        if (_stageOpen)
        {
            Stage.Update(snapshot, Ctx.Lyrics);
        }

        if (_lyricsPanelOpen)
        {
            LyricsPanel.Update(Ctx.Lyrics, snapshot);
        }

        EnsureLyricsForSnapshot(snapshot);
        PushDesktopLyrics(Ctx.Lyrics, snapshot);
        PushTaskbarLyrics();

        var currentId = snapshot.Track?.Id;
        if (!ReferenceEquals(snapshot.Queue, _lastQueue)
            || !ReferenceEquals(snapshot.Order, _lastOrder)
            || snapshot.Cursor != _lastCursor
            || currentId != _lastCurrentId)
        {
            _lastQueue = snapshot.Queue;
            _lastOrder = snapshot.Order;
            _lastCursor = snapshot.Cursor;
            _lastCurrentId = currentId;
            if (_queueOpen)
            {
                QueuePanel.Reset(snapshot.Queue, currentId, snapshot.Order, snapshot.Cursor);
            }
        }

        AutoCheckFavorite(snapshot.Track);
        UpdateTaskbarPlayer();
    }

    private void RefreshFavoriteSurfaces()
    {
        if (_snapshot == null)
        {
            return;
        }

        PlayerBar.Update(
            _snapshot,
            AppServices.Playback.Settings,
            _snapshot.Track == null ? null : Ctx.FavoriteOf(_snapshot.Track.Id));
    }

    private void AutoCheckFavorite(Track? track)
    {
        if (track == null || AppServices.Auth.CurrentSession == null)
        {
            return;
        }

        if (Ctx.FavoriteOf(track.Id) != null || _autoCheckedTrackId == track.Id)
        {
            return;
        }

        _autoCheckedTrackId = track.Id;
        _ = CheckFavoriteAsync(track);
    }

    private async Task CheckFavoriteAsync(Track track)
    {
        var result = await Ctx.Music.GetFavoriteStateAsync(track.Id).ConfigureAwait(true);
        if (result.Ok && _autoCheckedTrackId == track.Id)
        {
            Ctx.SetFavoriteState(track.Id, result.Value);
        }
    }

    private void OnListenNowActiveChanged(bool active)
    {
        PlayerBar.SetQueueVisible(!active);
        if (active && _queueOpen)
        {
            CloseQueue();
        }
    }

    private void ToggleQueue()
    {
        if (ListenNowView.IsFmActive)
        {
            if (_queueOpen)
            {
                CloseQueue();
            }

            return;
        }

        if (_queueOpen)
        {
            CloseQueue();
            return;
        }

        _queueOpen = true;
        var snapshot = _snapshot ?? AppServices.Playback.Snapshot();
        _snapshot = snapshot;
        QueuePanel.Show(snapshot.Queue, snapshot.Track?.Id, snapshot.Order, snapshot.Cursor);
        PlayerBar.QueueOpen = true;
        UpdateWindowChromeButtons();
    }

    private void CloseQueue()
    {
        _queueOpen = false;
        QueuePanel.Hide();
        PlayerBar.QueueOpen = false;
        UpdateWindowChromeButtons();
    }

    private bool LyricsSurfaceOpen => _lyricsPanelOpen
        || _stageOpen
        || ListenNowView.Visibility == Visibility.Visible
        || AppServices.Settings.Current.DesktopLyrics.Enabled
        || (AppServices.Settings.Current.TaskbarMediaControls
            && AppServices.Settings.Current.TaskbarPlayer.ShowLyrics);

    private void EnsureLyricsForSnapshot(PlaybackSnapshot snapshot)
    {
        var track = snapshot.Track;
        if (track == null || !LyricsSurfaceOpen || _lyricsTrackId == track.Id)
        {
            return;
        }

        _lyricsTrackId = track.Id;
        _ = Ctx.EnsureLyricsAsync(track);
    }

    private void ToggleDesktopLyrics()
    {
        var enabled = !AppServices.Settings.Current.DesktopLyrics.Enabled;
        _ = AppServices.Settings.UpdateAsync(s => s.DesktopLyrics.Enabled == enabled
            ? s
            : s with { DesktopLyrics = s.DesktopLyrics with { Enabled = enabled } });
    }

    private void ToggleLyricsPanel()
    {
        if (_lyricsPanelOpen)
        {
            CloseLyricsPanel();
            return;
        }

        if (_queueOpen)
        {
            CloseQueue();
        }

        _lyricsPanelOpen = true;
        var snapshot = _snapshot ?? AppServices.Playback.Snapshot();
        _snapshot = snapshot;
        PlayerBar.LyricsPanelOpen = true;
        LyricsPanel.Show(Ctx.Lyrics, snapshot);
        EnsureLyricsForSnapshot(snapshot);
        UpdateWindowChromeButtons();
    }

    private void CloseLyricsPanel()
    {
        _lyricsPanelOpen = false;
        LyricsPanel.Hide();
        PlayerBar.LyricsPanelOpen = false;
        UpdateWindowChromeButtons();
    }

    private void ApplyLyricsState(LyricsViewState state)
    {
        var snapshot = _snapshot;
        if (snapshot == null)
        {
            return;
        }

        if (_lyricsPanelOpen)
        {
            LyricsPanel.Update(state, snapshot);
        }

        if (_stageOpen)
        {
            Stage.Update(snapshot, state);
        }

        _lastDesktopKey = null;
        PushDesktopLyrics(state, snapshot);
        PushTaskbarLyrics();
    }

    private void SeekToLyric(double timeMs)
    {
        var state = Ctx.Lyrics;
        AppServices.Playback.Seek(Math.Max(0, timeMs / 1000 - state.OffsetSeconds));
    }

    private void StepLyricOffset(double delta)
    {
        var track = _snapshot?.Track;
        if (track == null)
        {
            return;
        }

        _ = Ctx.ChangeLyricOffsetAsync(track, Ctx.Lyrics.OffsetSeconds + delta);
    }

    private async Task ImportLyricAsync()
    {
        var track = _snapshot?.Track;
        if (track == null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "导入本地歌词",
            Filter = "歌词文件 (*.lrc;*.txt)|*.lrc;*.txt|所有文件 (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var doc = await Ctx.ImportLocalLyricAsync(track, dialog.FileName).ConfigureAwait(true);
            NoticeDialog.EnqueueInfo("本地歌词", $"已导入本地歌词（{doc.Lines.Count} 行）。");
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            NoticeDialog.EnqueueInfo("本地歌词", "导入失败，请重试。");
        }
    }

    private async Task RemoveLyricAsync()
    {
        var track = _snapshot?.Track;
        if (track == null)
        {
            return;
        }

        try
        {
            var removed = await Ctx.RemoveLocalLyricAsync(track).ConfigureAwait(true);
            NoticeDialog.EnqueueInfo(
                "本地歌词", removed ? "已移除本地歌词，改为读取云端歌词。" : "当前歌曲没有本地歌词。");
        }
        catch (Exception ex) when (ex is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            NoticeDialog.EnqueueInfo("本地歌词", "移除失败，请重试。");
        }
    }

    private void PushDesktopLyrics(LyricsViewState state, PlaybackSnapshot snapshot)
    {
        var lyricsSettings = AppServices.Settings.Current.DesktopLyrics;
        if (!lyricsSettings.Enabled || _desktopLyrics == null)
        {
            _lastDesktopKey = null;
            return;
        }

        var track = snapshot.Track;
        if (track == null)
        {
            _lastDesktopKey = null;
            _desktopLyrics.ForwardUpdate(null);
            return;
        }

        var doc = state.Status == LyricsStatus.Loading ? null : state.Doc;
        var lines = doc?.Lines;
        var activeIndex = doc is { Synced: true } && lines != null
            ? LyricsParser.ActiveIndex(lines, (snapshot.PositionSeconds + state.OffsetSeconds) * 1000)
            : -1;
        DesktopLyricLine? LineAt(int index)
        {
            if (lines == null || index < 0 || index >= lines.Count)
            {
                return null;
            }

            var line = lines[index];
            return new DesktopLyricLine(line.Text, line.Translation, line.Segments, LyricsParser.LineEndMs(lines, index));
        }
        var playing = snapshot.Playing && !snapshot.Buffering;
        var payload = new DesktopLyricsPayload(
            track.Title,
            track.Artists.Count > 0 ? track.Artists[0].Name : null,
            doc?.Synced == true,
            LineAt(activeIndex),
            LineAt(activeIndex >= 0 ? activeIndex + 1 : 0),
            state.OffsetSeconds,
            playing,
            lines);
        var key = $"{track.Id}|{activeIndex}|{lines?.Count ?? 0}|{state.Status}|{state.OffsetSeconds}|{playing}";
        if (key == _lastDesktopKey)
        {
            return;
        }

        _lastDesktopKey = key;
        _desktopLyrics.ForwardUpdate(payload);
    }

    private void PushTaskbarLyrics()
    {
        if (_taskbarPlayer == null)
        {
            return;
        }

        var snapshot = _snapshot;
        if (snapshot == null || snapshot.Track == null)
        {
            _taskbarPlayer.UpdateLyrics(null);
            return;
        }

        var state = Ctx.Lyrics;
        var doc = state.Status == LyricsStatus.Loading ? null : state.Doc;
        var lines = doc?.Lines;
        string? text = null;
        if (doc is { Synced: true } && lines != null)
        {
            var activeIndex = LyricsParser.ActiveIndex(
                lines, (snapshot.PositionSeconds + state.OffsetSeconds) * 1000);
            if (activeIndex >= 0 && activeIndex < lines.Count)
            {
                text = lines[activeIndex].Text;
            }
        }

        _taskbarPlayer.UpdateLyrics(text);
    }

    private void RunPlayerCommand(string action)
    {
        switch (action)
        {
            case "play-pause":
                AppServices.Playback.Toggle();
                break;
            case "next":
                AppServices.Playback.GoNext();
                break;
            case "previous":
                AppServices.Playback.GoPrevious();
                break;
            case "volume-up":
                _ = AppServices.Playback.StepVolumeAsync(0.1);
                break;
            case "volume-down":
                _ = AppServices.Playback.StepVolumeAsync(-0.1);
                break;
            case "mute":
                _ = AppServices.Playback.ToggleMuteAsync();
                break;
            case "like":
                var track = _snapshot?.Track;
                if (track == null)
                {
                    NoticeDialog.EnqueueInfo("收藏", "当前没有播放中的歌曲。");
                    break;
                }

                _ = Ctx.ToggleFavoriteAsync(track, Ctx.FavoriteOf(track.Id) != true);
                break;
        }
    }

    private void OpenStage()
    {
        _stageOpen = true;
        Stage.Show();
        var snapshot = _snapshot ?? AppServices.Playback.Snapshot();
        _snapshot = snapshot;
        Stage.Update(snapshot, Ctx.Lyrics);
        EnsureLyricsForSnapshot(snapshot);
        UpdateWindowChromeButtons();
    }

    private void CloseStage()
    {
        if (_stageFullscreen)
        {
            ExitStageFullscreen();
        }

        _stageOpen = false;
        Stage.Hide();
        UpdateWindowChromeButtons();
    }

    private void ToggleStageFullscreen()
    {
        if (!_stageOpen)
        {
            return;
        }

        if (_stageFullscreen)
        {
            ExitStageFullscreen();
        }
        else
        {
            EnterStageFullscreen();
        }
    }

    private void EnterStageFullscreen()
    {
        if (!_stageOpen || _stageFullscreen)
        {
            return;
        }

        _preFullscreenState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        _stageFullscreen = true;
        Stage.SetFullscreenState(true);
        _togglingFullscreen = true;
        try
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
            }

            WindowState = WindowState.Maximized;
        }
        finally
        {
            _togglingFullscreen = false;
        }

        ApplyWindowShellState();
    }

    private void ExitStageFullscreen()
    {
        if (!_stageFullscreen)
        {
            return;
        }

        _stageFullscreen = false;
        Stage.SetFullscreenState(false);
        _togglingFullscreen = true;
        try
        {
            if (_preFullscreenState == WindowState.Maximized)
            {
                if (WindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                }

                WindowState = WindowState.Maximized;
            }
            else
            {
                WindowState = WindowState.Normal;
            }
        }
        finally
        {
            _togglingFullscreen = false;
        }

        ApplyWindowShellState();
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (NoticeDialog.IsOpen)
        {
            if (e.Key is Key.Escape or Key.Return)
            {
                NoticeDialog.HandleKey(e.Key);
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.F11 && _stageOpen)
        {
            ToggleStageFullscreen();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Escape)
        {
            return;
        }

        if (_stageOpen && _stageFullscreen)
        {
            ExitStageFullscreen();
            e.Handled = true;
        }
        else if (_stageOpen)
        {
            CloseStage();
            e.Handled = true;
        }
        else if (_lyricsPanelOpen)
        {
            CloseLyricsPanel();
            e.Handled = true;
        }
        else if (_queueOpen)
        {
            CloseQueue();
            e.Handled = true;
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnCloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void ApplyWindowShellState()
    {
        if (!_togglingFullscreen && _stageFullscreen && WindowState == WindowState.Normal)
        {
            _stageFullscreen = false;
            Stage.SetFullscreenState(false);
        }

        var maximized = WindowState == WindowState.Maximized;
        if (maximized)
        {
            _restoreMaximized = true;
        }
        else if (WindowState == WindowState.Normal)
        {
            _restoreMaximized = false;
        }

        RootMargin.Margin = maximized ? default : NormalRootMargin;
        ResizeGrid.Margin = maximized ? default : NormalRootMargin;
        ResizeGrid.IsHitTestVisible = !maximized;
        var radius = maximized ? 0 : NormalCorner;
        var corner = new CornerRadius(radius);
        WindowShadowBorder.CornerRadius = corner;
        WindowRootClip.CornerRadius = corner;
        if (maximized)
        {
            WindowShadowBorder.Effect = null;
        }
        else
        {
            WindowShadowBorder.SetResourceReference(EffectProperty, "WindowShadow");
        }

        UpdateClip();
        MaximizeGlyph.Text = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
    }

    private void OnResizeEdgeDown(object sender, MouseButtonEventArgs e)
    {
        if (WindowState != WindowState.Normal || sender is not FrameworkElement { Tag: string direction })
        {
            return;
        }

        var code = direction switch
        {
            "n" => 3, "s" => 6, "w" => 1, "e" => 2,
            "nw" => 4, "ne" => 5, "sw" => 7, "se" => 8,
            _ => 0,
        };
        if (code == 0)
        {
            return;
        }

        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        e.Handled = true;
        SendMessage(handle, WmSysCommand, (IntPtr)(ScSize + code), IntPtr.Zero);
    }

    private void UpdateClip()
    {
        if (WindowState == WindowState.Maximized)
        {
            WindowRootClip.Clip = null;
            return;
        }

        WindowRootClip.Clip = new RectangleGeometry(
            new Rect(0, 0, WindowRootClip.ActualWidth, WindowRootClip.ActualHeight), NormalCorner, NormalCorner);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmGetMinMaxInfo)
        {
            HandleGetMinMaxInfo(hwnd, lParam);
            handled = true;
        }
        else if (msg == WmDisplayChange || (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage))
        {
            Dispatcher.BeginInvoke(new Action(RecoverTaskbarPlayer));
        }

        return IntPtr.Zero;
    }

    private void HandleGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        var dpiX = 1.0;
        var dpiY = 1.0;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            dpiX = target.TransformToDevice.M11;
            dpiY = target.TransformToDevice.M22;
        }

        mmi.ptMinTrackSize.x = (int)Math.Ceiling(MinWidth * dpiX);
        mmi.ptMinTrackSize.y = (int)Math.Ceiling(MinHeight * dpiY);
        var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var bounds = _stageFullscreen ? info.rcMonitor : info.rcWork;
                mmi.ptMaxPosition.x = Math.Abs(bounds.Left - info.rcMonitor.Left);
                mmi.ptMaxPosition.y = Math.Abs(bounds.Top - info.rcMonitor.Top);
                mmi.ptMaxSize.x = Math.Abs(bounds.Right - bounds.Left);
                mmi.ptMaxSize.y = Math.Abs(bounds.Bottom - bounds.Top);
            }
        }

        Marshal.StructureToPtr(mmi, lParam, true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public int dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    private void UpdateWindowChromeButtons()
    {
        var overlayOpen = _queueOpen || _lyricsPanelOpen || _stageOpen;
        WindowButtons.Visibility = overlayOpen ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ApplyView(AppView view)
    {
        var authenticated = AppServices.Auth.CurrentSession != null;
        var hint = view.Kind switch
        {
            AppViewKind.Hall => "编辑为你挑选的歌单、新歌与榜单",
            AppViewKind.ListenNow => "基于你的听歌口味实时漫游，边听边调教推荐",
            AppViewKind.DailyRecommend => "根据你的听歌口味精选 30 首歌曲，每日更新",
            AppViewKind.Favorites => "收藏的全部歌曲，向下滚动自动加载",
            AppViewKind.Playlists => "自建、收藏与榜单",
            AppViewKind.Search => "按歌名或艺人查找",
            AppViewKind.History => "本机记录与华为服务端记录",
            AppViewKind.Downloads => "本机下载任务与已完成记录",
            AppViewKind.Settings => "播放、界面与隐私偏好",
            _ => string.Empty,
        };
        var (eyebrow, title) = view.Kind switch
        {
            AppViewKind.Hall => ("Explore", "音乐厅"),
            AppViewKind.ListenNow => ("Listen Now", "现在就听"),
            AppViewKind.DailyRecommend => ("Daily 30", "每日推荐"),
            AppViewKind.Favorites => ("Library", "我的收藏"),
            AppViewKind.Playlists => ("Collections", "我的歌单"),
            AppViewKind.Playlist => ("Collection", "歌单详情"),
            AppViewKind.Search => ("Search", "搜索"),
            AppViewKind.History => ("History", "播放历史"),
            AppViewKind.Downloads => ("Downloads", "下载"),
            AppViewKind.Album => ("Album", "专辑"),
            AppViewKind.Artist => ("Artist", "歌手"),
            AppViewKind.Settings => ("Preferences", "设置"),
            _ => (string.Empty, string.Empty),
        };
        EyebrowText.Text = eyebrow;
        TitleText.Text = title;
        SubText.Text = view.Kind is AppViewKind.Settings or AppViewKind.Downloads || authenticated
            ? hint : "登录后即可浏览你的音乐库";
        EmptyPanel.Visibility = authenticated || view.Kind is AppViewKind.Settings or AppViewKind.Downloads
            ? Visibility.Collapsed : Visibility.Visible;
        HallView.Visibility = authenticated && view.Kind == AppViewKind.Hall
            ? Visibility.Visible : Visibility.Collapsed;
        ListenNowView.Visibility = authenticated && view.Kind == AppViewKind.ListenNow
            ? Visibility.Visible : Visibility.Collapsed;
        DailyRecommendView.Visibility = authenticated && view.Kind == AppViewKind.DailyRecommend
            ? Visibility.Visible : Visibility.Collapsed;
        FavoritesView.Visibility = authenticated && view.Kind == AppViewKind.Favorites
            ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsView.Visibility = authenticated && view.Kind == AppViewKind.Playlists
            ? Visibility.Visible : Visibility.Collapsed;
        PlaylistDetailView.Visibility = authenticated && view.Kind == AppViewKind.Playlist
            ? Visibility.Visible : Visibility.Collapsed;
        SearchView.Visibility = authenticated && view.Kind == AppViewKind.Search
            ? Visibility.Visible : Visibility.Collapsed;
        HistoryView.Visibility = authenticated && view.Kind == AppViewKind.History
            ? Visibility.Visible : Visibility.Collapsed;
        AlbumView.Visibility = authenticated && view.Kind == AppViewKind.Album
            ? Visibility.Visible : Visibility.Collapsed;
        ArtistView.Visibility = authenticated && view.Kind == AppViewKind.Artist
            ? Visibility.Visible : Visibility.Collapsed;
        DownloadsView.Visibility = view.Kind == AppViewKind.Downloads
            ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = view.Kind == AppViewKind.Settings
            ? Visibility.Visible : Visibility.Collapsed;
        NavHall.Tag = view.Kind == AppViewKind.Hall ? "active" : null;
        NavListenNow.Tag = view.Kind == AppViewKind.ListenNow ? "active" : null;
        NavDailyRecommend.Tag = view.Kind == AppViewKind.DailyRecommend ? "active" : null;
        NavFavorites.Tag = view.Kind == AppViewKind.Favorites ? "active" : null;
        NavPlaylists.Tag = view.Kind is AppViewKind.Playlists or AppViewKind.Playlist ? "active" : null;
        NavSearch.Tag = view.Kind == AppViewKind.Search ? "active" : null;
        NavHistory.Tag = view.Kind == AppViewKind.History ? "active" : null;
        NavDownloads.Tag = view.Kind == AppViewKind.Downloads ? "active" : null;
        NavSettings.Tag = view.Kind == AppViewKind.Settings ? "active" : null;
        if (view.Kind == AppViewKind.Settings)
        {
            SettingsView.Activate();
            return;
        }

        if (view.Kind == AppViewKind.Downloads)
        {
            DownloadsView.Activate();
            return;
        }

        if (!authenticated)
        {
            return;
        }

        switch (view.Kind)
        {
            case AppViewKind.Hall:
                HallView.Activate();
                break;
            case AppViewKind.ListenNow:
                ListenNowView.Activate();
                EnsureLyricsForSnapshot(_snapshot ?? AppServices.Playback.Snapshot());
                break;
            case AppViewKind.DailyRecommend:
                DailyRecommendView.Activate();
                break;
            case AppViewKind.Favorites:
                FavoritesView.Activate();
                break;
            case AppViewKind.Playlists:
                PlaylistsView.Activate();
                break;
            case AppViewKind.Playlist when view.Playlist != null:
                PlaylistDetailView.Show(view.Playlist);
                break;
            case AppViewKind.Search:
                SearchView.Show(view.Query);
                break;
            case AppViewKind.History:
                HistoryView.Show();
                break;
            case AppViewKind.Album when view.AlbumId != null:
                AlbumView.Show(view.AlbumId);
                break;
            case AppViewKind.Artist when view.ArtistId != null:
                ArtistView.Show(view.ArtistId);
                break;
        }
    }

    private void RefreshStatusFoot()
    {
        var status = AppServices.Auth.Status().Value!;
        var authenticated = status.Authenticated;
        ReloginButton.Visibility = authenticated ? Visibility.Visible : Visibility.Collapsed;
        LogoutButton.Visibility = authenticated ? Visibility.Visible : Visibility.Collapsed;
        LoginButton.Visibility = authenticated ? Visibility.Collapsed : Visibility.Visible;
        var profile = AppServices.Auth.CurrentSession?.Profile;
        AccountCard.Visibility = authenticated ? Visibility.Visible : Visibility.Collapsed;
        AccountAvatar.SourceUrl = authenticated ? profile?.AvatarUrl : null;
        var nickname = !string.IsNullOrWhiteSpace(profile?.Nickname) ? profile!.Nickname : "华为音乐用户";
        AccountNicknameText.Text = nickname;
        AccountCard.ToolTip = !string.IsNullOrWhiteSpace(profile?.Nickname) ? profile!.Nickname : "已登录华为账号";
        var securityNotice = status.Notice;
        if (securityNotice != null && securityNotice != _lastSecurityNotice)
        {
            NoticeDialog.EnqueueInfo("安全提示", securityNotice);
        }

        _lastSecurityNotice = securityNotice;
    }

    private async Task HydrateAccountProfileAsync()
    {
        try
        {
            var session = AppServices.Auth.CurrentSession;
            if (_quitting
                || session == null
                || (!string.IsNullOrWhiteSpace(session.Profile?.Nickname)
                    && !string.IsNullOrWhiteSpace(session.Profile?.AvatarUrl)))
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(session.Oauth?.AccessToken))
            {
                var fetched = await LoginService.TryFetchProfileAsync(session.Oauth.AccessToken)
                    .ConfigureAwait(true);
                if (_quitting)
                {
                    return;
                }

                if (fetched != null)
                {
                    await AppServices.Auth.UpdateProfileAsync(fetched).ConfigureAwait(true);
                    return;
                }
            }

            await AppServices.Auth.RefreshAsync(forceExpired: true).ConfigureAwait(true);
        }
        catch
        {
        }
    }

    private async Task ResetPersonalStateAsync()
    {
        await AppServices.Playback.ResetAsync().ConfigureAwait(true);
        await Ctx.ClearPersonalStateAsync().ConfigureAwait(true);
        var authenticated = AppServices.Auth.CurrentSession != null;
        HallView.ResetAccount(authenticated);
        ListenNowView.ResetAccount();
        DailyRecommendView.ResetAccount();
        FavoritesView.ResetAccount(authenticated);
        PlaylistsView.ResetAccount(false);
        SearchView.ResetAccount();
        HistoryView.ResetAccount();
        AlbumView.ResetAccount();
        ArtistView.ResetAccount();
        PlaylistDetailView.ResetAccount();
        _autoCheckedTrackId = null;
        _lastQueue = null;
        _lastOrder = null;
        _lastCursor = -1;
        _lastCurrentId = null;
        _lyricsTrackId = null;
        _lastDesktopKey = null;
        _snapshot = null;
        Ctx.ClearNavigation();
        CoverImage.ClearCache();
        CloseQueue();
        CloseLyricsPanel();
        CloseStage();
    }

    private async void OnLoginClick(object sender, RoutedEventArgs e)
        => await StartLoginFlowAsync();

    private async Task StartLoginFlowAsync()
    {
        SetLoginButtons(false);
        var result = await AppServices.Auth.LoginAsync().ConfigureAwait(true);
        if (result.Ok)
        {
            await ResetPersonalStateAsync().ConfigureAwait(true);
            Ctx.Navigate(new AppView(AppViewKind.Hall));
            RefreshStatusFoot();
            NoticeDialog.EnqueueInfo("账号", "登录成功。");
        }
        else
        {
            NoticeDialog.EnqueueInfo("登录失败", result.Error!.Message);
        }

        SetLoginButtons(true);
    }

    private void EnqueueNoticeWithLoginAction(string title, string message)
    {
        if (message.Contains("重新扫码登录"))
        {
            NoticeDialog.EnqueueConfirm(title, message, "重新登录", false, () => _ = StartLoginFlowAsync());
            return;
        }

        if (message.Contains("请先登录"))
        {
            NoticeDialog.EnqueueConfirm(title, message, "去登录", false, () => _ = StartLoginFlowAsync());
            return;
        }

        NoticeDialog.EnqueueInfo(title, message);
    }

    private async void OnLogoutClick(object sender, RoutedEventArgs e)
    {
        SetLoginButtons(false);
        var result = await AppServices.Auth.LogoutAsync().ConfigureAwait(true);
        if (!result.Ok)
        {
            NoticeDialog.EnqueueInfo("退出失败", result.Error!.Message);
            SetLoginButtons(true);
            return;
        }

        await ResetPersonalStateAsync().ConfigureAwait(true);
        Ctx.Navigate(new AppView(AppViewKind.Hall));
        RefreshStatusFoot();
        NoticeDialog.EnqueueInfo("账号", "已退出本机账号。");
        SetLoginButtons(true);
    }

    private void SetLoginButtons(bool enabled)
    {
        LoginButton.IsEnabled = enabled;
        ReloginButton.IsEnabled = enabled;
        LogoutButton.IsEnabled = enabled;
    }

    private void OnNavHallClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.Hall));
    }

    private void OnNavListenNowClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.ListenNow));
    }

    private void OnNavDailyRecommendClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.DailyRecommend));
    }

    private void OnNavFavoritesClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.Favorites));
    }

    private void OnNavPlaylistsClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.Playlists));
    }

    private void OnNavSearchClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.Search));
    }

    private void OnNavHistoryClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.History));
    }

    private void OnNavDownloadsClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.Downloads));
    }

    private void OnNavSettingsClick(object sender, RoutedEventArgs e)
    {
        Ctx.Navigate(new AppView(AppViewKind.Settings));
    }

    private void Stage_Loaded(object sender, RoutedEventArgs e)
    {

    }
}
