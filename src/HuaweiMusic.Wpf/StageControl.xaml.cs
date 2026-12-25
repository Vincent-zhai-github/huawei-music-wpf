using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class StageControl : UserControl
{
    private readonly ObservableCollection<LyricRowItem> _rows = new();
    private bool _karaokeRunning;
    private bool _syncing;
    private bool _syncingSelection;
    private LyricsDoc? _loadedDoc;
    private string? _loadedTrackId;
    private bool _following = true;
    private LyricsViewState _lyrics = new(null, LyricsStatus.Idle, null, 0);
    private PlaybackSnapshot? _snapshot;
    private bool _dragging;
    private bool _open;
    private bool _fullscreen;
    private int _centeredIndex = -1;
    private int _activeIndex = -1;

    public StageControl()
    {
        InitializeComponent();
        Lines.ItemsSource = _rows;
        LyricScroll.AttachEdgePadding(Lines, () => _following);
        Unloaded += (_, _) => StopKaraoke();
        SizeChanged += (_, e) => UpdateStageScale(e.NewSize.Width);
    }

    private const double ScaleReferenceWidth = 1400;
    private const double ScaleMax = 1.35;

    private void UpdateStageScale(double width)
    {
        var scale = Math.Clamp(width / ScaleReferenceWidth, 1.0, ScaleMax);
        StageContentScale.ScaleX = scale;
        StageContentScale.ScaleY = scale;
        StageControlsScale.ScaleX = scale;
        StageControlsScale.ScaleY = scale;
    }

    public event Action? CloseRequested;

    public event Action? FullscreenToggleRequested;

    public event Action? ToggleRequested;

    public event Action? PreviousRequested;

    public event Action? NextRequested;

    public event Action<double>? SeekRequested;

    public event Action<double>? OffsetStepRequested;

    public event Action<double>? SeekToLyricRequested;

    public Func<double>? LivePosition { get; set; }

    public bool IsOpen => Root.Visibility == Visibility.Visible;

    public bool IsFullscreen => _fullscreen;

    public void SetFullscreenState(bool fullscreen)
    {
        _fullscreen = fullscreen;
        FullscreenGlyph.Text = fullscreen ? "\uE73F" : "\uE740";
        FullscreenButton.ToolTip = fullscreen ? "退出全屏 (Esc / F11)" : "全屏 (F11)";
    }

    public void Show()
    {
        _open = true;
        Root.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(320);
        Root.BeginAnimation(OpacityProperty, null);
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        CoverHost.BeginAnimation(OpacityProperty, null);
        CoverHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CoverShift.BeginAnimation(TranslateTransform.YProperty, null);
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.9, 1, duration) { EasingFunction = ease });
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.9, 1, duration) { EasingFunction = ease });
        CoverShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(26, 0, duration) { EasingFunction = ease });
    }

    public void Hide()
    {
        StopKaraoke();
        if (!_open)
        {
            Root.Visibility = Visibility.Collapsed;
            return;
        }

        _open = false;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = TimeSpan.FromMilliseconds(200);
        var fade = new DoubleAnimation(1, 0, duration) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (_open)
            {
                return;
            }

            Root.BeginAnimation(OpacityProperty, null);
            CoverHost.BeginAnimation(OpacityProperty, null);
            CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            CoverShift.BeginAnimation(TranslateTransform.YProperty, null);
            Root.Opacity = 1;
            CoverHost.Opacity = 1;
            CoverScale.ScaleX = 1;
            CoverScale.ScaleY = 1;
            CoverShift.Y = 0;
            Root.Visibility = Visibility.Collapsed;
        };
        Root.BeginAnimation(OpacityProperty, fade);
        CoverScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 0.94, duration) { EasingFunction = ease });
        CoverScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 0.94, duration) { EasingFunction = ease });
        CoverShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, 18, duration) { EasingFunction = ease });
    }

    public void Update(PlaybackSnapshot snapshot, LyricsViewState lyrics)
    {
        _snapshot = snapshot;
        _lyrics = lyrics;
        _syncing = true;
        try
        {
            var track = snapshot.Track;
            Cover.SourceUrl = track?.CoverUrl;
            Backdrop.SourceUrl = track?.CoverUrl;
            TitleText.Text = track?.Title ?? "尚未选择歌曲";
            var artists = track == null
                ? string.Empty
                : string.Join(" / ", track.Artists.Select(artist => artist.Name));
            ArtistText.Text = track == null ? string.Empty : artists.Length > 0 ? artists : "未知艺人";
            AlbumText.Text = track?.Album?.Title ?? string.Empty;
            AlbumText.Visibility = track?.Album == null ? Visibility.Collapsed : Visibility.Visible;
            if (track != null && snapshot.ActualQuality is { } quality)
            {
                QualityText.Text = Qualities.LabelOf(quality);
                QualityBadge.Visibility = Visibility.Visible;
            }
            else
            {
                QualityText.Text = string.Empty;
                QualityBadge.Visibility = Visibility.Collapsed;
            }
            PlayGlyph.Visibility = snapshot.Playing ? Visibility.Collapsed : Visibility.Visible;
            PauseGlyph.Visibility = snapshot.Playing ? Visibility.Visible : Visibility.Collapsed;
            PlayButton.ToolTip = snapshot.Playing ? "暂停" : "播放";
            var disabled = snapshot.Queue.Count == 0;
            PreviousButton.IsEnabled = !disabled;
            NextButton.IsEnabled = !disabled;
            var duration = snapshot.DurationSeconds;
            var seekMax = duration > 0 ? duration : 1;
            PositionSlider.Maximum = seekMax;
            if (!_dragging)
            {
                PositionSlider.Value = Math.Clamp(snapshot.PositionSeconds, 0, seekMax);
            }

            PositionText.Text = UiText.FormatDuration(Math.Min(snapshot.PositionSeconds, seekMax));
            DurationText.Text = UiText.FormatDuration(duration > 0 ? duration : null);
            PositionSlider.IsEnabled = duration > 0;
            OffsetText.Text = UiText.FormatOffset(lyrics.OffsetSeconds);
            var synced = lyrics.Doc is { Synced: true };
            OffsetBackButton.IsEnabled = synced;
            OffsetForwardButton.IsEnabled = synced;
            FollowText.Text = _following ? "跟随中" : "已暂停";
            FollowButton.Tag = _following ? "on" : null;
            UpdateLyrics(lyrics, snapshot);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateLyrics(LyricsViewState state, PlaybackSnapshot snapshot)
    {
        var doc = state.Status == LyricsStatus.Loading ? null : state.Doc;
        var lines = doc?.Lines ?? Array.Empty<LyricLine>();
        var source = doc?.Source;
        if (source is { Length: > 0 } && source != "huawei" && doc!.MatchedTitle != null)
        {
            SourceText.Text = $"歌词来自 {LyricSourceLabel(source)} · 匹配「{doc.MatchedTitle}」";
            SourceText.Visibility = Visibility.Visible;
        }
        else if (source is { Length: > 0 } && source != "huawei")
        {
            SourceText.Text = $"歌词来自 {LyricSourceLabel(source)}";
            SourceText.Visibility = Visibility.Visible;
        }
        else
        {
            SourceText.Visibility = Visibility.Collapsed;
        }

        if (lines.Count == 0)
        {
            EmptyHint.Text = state.Status == LyricsStatus.Loading
                ? "正在读取歌词…"
                : state.Doc != null
                    ? "这首暂时没有歌词。"
                    : "暂时无法读取歌词。";
            EmptyHint.Visibility = Visibility.Visible;
            Lines.Visibility = Visibility.Collapsed;
            _rows.Clear();
            _loadedDoc = null;
            _loadedTrackId = null;
            _centeredIndex = -1;
            _activeIndex = -1;
            StopKaraoke();
            return;
        }

        EmptyHint.Visibility = Visibility.Collapsed;
        Lines.Visibility = Visibility.Visible;
        if (!ReferenceEquals(_loadedDoc, doc) || _loadedTrackId != state.TrackId)
        {
            _syncingSelection = true;
            try
            {
                _rows.Clear();
                for (var index = 0; index < lines.Count; index++)
                {
                    _rows.Add(new LyricRowItem(lines[index], stage: true, LyricsParser.LineEndMs(lines, index)));
                }
            }
            finally
            {
                _syncingSelection = false;
            }

            _loadedDoc = doc;
            _loadedTrackId = state.TrackId;
            _following = true;
            _centeredIndex = -1;
            _activeIndex = -1;
        }

        FollowText.Text = _following ? "跟随中" : "已暂停";
        FollowButton.Tag = _following ? "on" : null;
        SyncActiveLine(LivePosition?.Invoke() ?? snapshot.PositionSeconds, snapshot);
    }

    private void StartKaraoke()
    {
        if (_karaokeRunning)
        {
            return;
        }

        _karaokeRunning = true;
        CompositionTarget.Rendering += OnKaraokeRendering;
    }

    private void StopKaraoke()
    {
        if (!_karaokeRunning)
        {
            return;
        }

        _karaokeRunning = false;
        CompositionTarget.Rendering -= OnKaraokeRendering;
    }

    private void OnKaraokeRendering(object? sender, EventArgs e)
    {
        if (Root.Visibility != Visibility.Visible || _snapshot is not { } snapshot)
        {
            StopKaraoke();
            return;
        }

        SyncActiveLine(LivePosition?.Invoke() ?? snapshot.PositionSeconds, snapshot);
    }

    private void SyncActiveLine(double positionSeconds, PlaybackSnapshot snapshot)
    {
        if (_loadedDoc is not { Synced: true } doc || _rows.Count == 0)
        {
            StopKaraoke();
            return;
        }

        var progressMs = (positionSeconds + _lyrics.OffsetSeconds) * 1000;
        var activeIndex = LyricsParser.ActiveIndex(doc.Lines, progressMs);

        if (_activeIndex != activeIndex)
        {
            var animateRow = _activeIndex >= 0 && activeIndex >= 0;
            for (var index = 0; index < _rows.Count; index++)
            {
                _rows[index].SetActive(index == activeIndex);
            }

            _activeIndex = activeIndex;
            if (animateRow)
            {
                AnimateActiveRow(activeIndex);
            }
        }

        if (_following && activeIndex >= 0 && activeIndex != _centeredIndex)
        {
            var item = _rows[activeIndex];
            if (!ReferenceEquals(Lines.SelectedItem, item))
            {
                _syncingSelection = true;
                try
                {
                    Lines.SelectedItem = item;
                }
                finally
                {
                    _syncingSelection = false;
                }
            }

            Lines.UpdateLayout();
            var animate = _centeredIndex >= 0;
            if (LyricScroll.CenterRow(Lines, activeIndex, animate))
            {
                _centeredIndex = activeIndex;
            }
            else
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    Lines.UpdateLayout();
                    if (_following && LyricScroll.CenterRow(Lines, activeIndex, animate: false))
                    {
                        _centeredIndex = activeIndex;
                    }
                });
            }
        }

        if (_activeIndex >= 0 && _activeIndex < _rows.Count)
        {
            var row = _rows[_activeIndex];
            row.ProgressMs = row.HasSegments ? progressMs : -1;
        }

        if (snapshot.Playing && !snapshot.Buffering && LivePosition != null)
        {
            StartKaraoke();
        }
        else
        {
            StopKaraoke();
        }
    }

    private void AnimateActiveRow(int index)
    {
        if (Lines.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
        {
            return;
        }

        if (container.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            container.RenderTransformOrigin = new Point(0.5, 0.5);
            container.RenderTransform = scale;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleDuration = TimeSpan.FromMilliseconds(300);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.76, 1.0, scaleDuration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.76, 1.0, scaleDuration) { EasingFunction = ease });
        container.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    private static string LyricSourceLabel(string source)
    {
        return source switch
        {
            "huawei" => "华为音乐",
            "kugou" => "酷狗音乐",
            "lrclib" => "LRCLIB",
            "local" => "本地文件",
            _ => source,
        };
    }

    private void OnRootMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }

        if (IsInteractiveSource(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            e.Handled = true;
            FullscreenToggleRequested?.Invoke();
            return;
        }

        if (e.ClickCount != 1 || _fullscreen)
        {
            return;
        }

        if (Window.GetWindow(this) is not Window window)
        {
            return;
        }

        e.Handled = true;
        try
        {
            window.DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static bool IsInteractiveSource(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or Slider or ScrollBar or Thumb or TextBoxBase or ComboBox or ListBoxItem or ListViewItem)
            {
                return true;
            }

            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke();
    }

    private void OnFullscreenClick(object sender, RoutedEventArgs e)
    {
        FullscreenToggleRequested?.Invoke();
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

    private void OnFollowClick(object sender, RoutedEventArgs e)
    {
        _following = true;
        FollowText.Text = "跟随中";
        FollowButton.Tag = "on";
        if (_activeIndex >= 0 && _activeIndex < _rows.Count)
        {
            if (LyricScroll.CenterRow(Lines, _activeIndex, animate: true))
            {
                _centeredIndex = _activeIndex;
                return;
            }
        }

        _centeredIndex = -1;
        if (_snapshot != null)
        {
            UpdateLyrics(_lyrics, _snapshot);
        }
    }

    private void OnOffsetBackClick(object sender, RoutedEventArgs e)
    {
        OffsetStepRequested?.Invoke(-0.5);
    }

    private void OnOffsetForwardClick(object sender, RoutedEventArgs e)
    {
        OffsetStepRequested?.Invoke(0.5);
    }

    private void OnLinesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || Lines.SelectedItem is not LyricRowItem row || row.TimeMs is not { } timeMs)
        {
            return;
        }

        SeekToLyricRequested?.Invoke(timeMs);
    }

    private void OnLinesWheel(object sender, MouseWheelEventArgs e)
    {
        LyricScroll.CancelScroll(Lines);
        _following = false;
        FollowText.Text = "已暂停";
        FollowButton.Tag = null;
    }

    private void OnLinesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            LyricScroll.CancelScroll(Lines);
            _following = false;
            FollowText.Text = "已暂停";
            FollowButton.Tag = null;
        }
    }

    private void OnPositionDragStarted(object sender, DragStartedEventArgs e)
    {
        _dragging = true;
    }

    private void OnPositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncing || !PositionSlider.IsEnabled)
        {
            return;
        }

        PositionText.Text = UiText.FormatDuration(PositionSlider.Value);
        if (_dragging)
        {
            return;
        }

        SeekRequested?.Invoke(PositionSlider.Value);
    }

    private void OnPositionDragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        PositionText.Text = UiText.FormatDuration(PositionSlider.Value);
        SeekRequested?.Invoke(PositionSlider.Value);
    }
}
