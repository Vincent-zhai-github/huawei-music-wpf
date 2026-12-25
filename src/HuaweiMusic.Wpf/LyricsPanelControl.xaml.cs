using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class LyricRowItem : INotifyPropertyChanged
{
    private static readonly Brush PanelActiveBrush = Frozen(Color.FromRgb(200, 32, 46));

    private static readonly Brush PanelUnsungBrush = Frozen(Color.FromRgb(0x9A, 0x9A, 0x9E));

    private static readonly Brush StageActiveBrush = Brushes.White;

    private static readonly Brush StageIdleBrush = Frozen(Color.FromArgb(0x61, 0xF6, 0xF5, 0xF2));

    private static readonly Brush StageFaintBrush = Frozen(Color.FromArgb(0x52, 0xF6, 0xF5, 0xF2));

    private static readonly Brush StageUnsungBrush = Frozen(Color.FromArgb(0x66, 0xF6, 0xF5, 0xF2));

    private static readonly Brush StageTranslationActiveBrush = Frozen(Color.FromArgb(0xC7, 0xF6, 0xF5, 0xF2));

    private static readonly Brush StageTranslationIdleBrush = Frozen(Color.FromArgb(0x7A, 0xF6, 0xF5, 0xF2));

    private readonly bool _stage;
    private bool _active;
    private double _progressMs = -1;

    public LyricRowItem(LyricLine line, bool stage, double? endMs = null)
    {
        _stage = stage;
        Text = line.Text.Length > 0 ? line.Text : "♪";
        Translation = line.Translation ?? string.Empty;
        Segments = line.Segments is { Count: > 0 } ? line.Segments : null;
        IsNoTime = line.TimeMs == null;
        TranslationVisibility = string.IsNullOrEmpty(Translation) ? Visibility.Collapsed : Visibility.Visible;
        TimeMs = line.TimeMs;
        EndMs = endMs;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text { get; }

    public string Translation { get; }

    public bool IsNoTime { get; }

    public Visibility TranslationVisibility { get; }

    public double? TimeMs { get; }

    public double? EndMs { get; }

    public IReadOnlyList<LyricSegment>? Segments { get; }

    public bool HasSegments => Segments != null;

    public bool Active => _active;

    public double ProgressMs
    {
        get => _progressMs;
        set
        {
            if (Math.Abs(_progressMs - value) < 0.5)
            {
                return;
            }

            _progressMs = value;
            Raise(nameof(ProgressMs));
        }
    }

    public FontWeight Weight => _stage
        ? IsNoTime ? FontWeights.Medium : _active ? FontWeights.Bold : FontWeights.SemiBold
        : _active ? FontWeights.Bold : FontWeights.Normal;

    public double StageFontSize => _active && !IsNoTime ? 30 : 20;

    public Brush Foreground => _stage
        ? IsNoTime ? StageFaintBrush : _active ? StageActiveBrush : StageIdleBrush
        : _active ? PanelActiveBrush : Brushes.Black;

    public Brush TranslationForeground => _stage
        ? _active ? StageTranslationActiveBrush : StageTranslationIdleBrush
        : Brushes.Black;

    public Brush UnsungBrush => _stage ? StageUnsungBrush : PanelUnsungBrush;

    public void SetActive(bool active)
    {
        if (_active == active)
        {
            return;
        }

        _active = active;
        if (!active)
        {
            _progressMs = -1;
        }

        Raise(nameof(Weight));
        Raise(nameof(StageFontSize));
        Raise(nameof(Foreground));
        Raise(nameof(TranslationForeground));
        Raise(nameof(ProgressMs));
        Raise(nameof(Active));
    }

    private void Raise(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public partial class LyricsPanelControl : UserControl
{
    private readonly ObservableCollection<LyricRowItem> _rows = new();
    private bool _karaokeRunning;
    private LyricsViewState _state = new(null, LyricsStatus.Idle, null, 0);
    private PlaybackSnapshot? _snapshot;
    private LyricsDoc? _loadedDoc;
    private string? _loadedTrackId;
    private bool _following = true;
    private bool _syncingSelection;
    private int _activeIndex = -1;
    private int _centeredIndex = -1;

    public LyricsPanelControl()
    {
        InitializeComponent();
        Lines.ItemsSource = _rows;
        LyricScroll.AttachEdgePadding(Lines, () => _following);
        Unloaded += (_, _) => StopKaraoke();
    }

    public event Action<double>? SeekToLyricRequested;

    public event Action<double>? OffsetStepRequested;

    public event Action? StageRequested;

    public event Action? ImportRequested;

    public event Action? RemoveLocalRequested;

    public event Action? CloseRequested;

    public Func<double>? LivePosition { get; set; }

    public bool IsOpen => Root.Visibility == Visibility.Visible;

    public void Show(LyricsViewState state, PlaybackSnapshot snapshot)
    {
        Root.Visibility = Visibility.Visible;
        Update(state, snapshot);
    }

    public void Hide()
    {
        Root.Visibility = Visibility.Collapsed;
        StopKaraoke();
        _loadedDoc = null;
        _loadedTrackId = null;
        _activeIndex = -1;
        _centeredIndex = -1;
    }

    public void Update(LyricsViewState state, PlaybackSnapshot snapshot)
    {
        if (Root.Visibility != Visibility.Visible)
        {
            return;
        }

        _state = state;
        _snapshot = snapshot;
        var doc = state.Status == LyricsStatus.Loading ? null : state.Doc;
        var lines = doc?.Lines ?? Array.Empty<LyricLine>();
        var source = doc?.Source;
        if (source is { Length: > 0 } && source != "huawei")
        {
            var matched = doc!.MatchedTitle != null
                ? $" · 匹配「{doc.MatchedTitle}{(doc.MatchedArtist != null ? $" - {doc.MatchedArtist}" : string.Empty)}」"
                : string.Empty;
            SourceText.Text = $"歌词来自 {LyricSourceLabel(source)}{matched}";
            SourceText.Visibility = Visibility.Visible;
        }
        else
        {
            SourceText.Visibility = Visibility.Collapsed;
        }

        var loading = state.Status == LyricsStatus.Loading;
        if (lines.Count == 0)
        {
            EmptyText.Text = loading ? "正在读取歌词…" : "暂无歌词。可以换一首，或稍后重试。";
            EmptyText.Visibility = Visibility.Visible;
            Lines.Visibility = Visibility.Collapsed;
            _rows.Clear();
            _loadedDoc = null;
            _loadedTrackId = null;
            _activeIndex = -1;
            _centeredIndex = -1;
            StopKaraoke();
            FollowButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            EmptyText.Visibility = Visibility.Collapsed;
            Lines.Visibility = Visibility.Visible;
            RebuildLines(state, snapshot);
        }

        ImportButton.Content = source == "local" ? "重新导入" : "导入本地歌词";
        RemoveLocalButton.Visibility = source == "local" ? Visibility.Visible : Visibility.Collapsed;

        var synced = doc is { Synced: true } && lines.Count > 0;
        OffsetText.Text = UiText.FormatOffset(state.OffsetSeconds);
        OffsetBackButton.IsEnabled = synced;
        OffsetForwardButton.IsEnabled = synced;
    }

    private void RebuildLines(LyricsViewState state, PlaybackSnapshot snapshot)
    {
        var doc = state.Doc!;
        var lines = doc.Lines;
        if (!ReferenceEquals(_loadedDoc, doc) || _loadedTrackId != state.TrackId)
        {
            _syncingSelection = true;
            try
            {
                _rows.Clear();
                for (var index = 0; index < lines.Count; index++)
                {
                    _rows.Add(new LyricRowItem(lines[index], stage: false, LyricsParser.LineEndMs(lines, index)));
                }
            }
            finally
            {
                _syncingSelection = false;
            }

            _loadedDoc = doc;
            _loadedTrackId = state.TrackId;
            _following = true;
            _activeIndex = -1;
            _centeredIndex = -1;
        }

        FollowButton.Visibility = doc.Synced && !_following ? Visibility.Visible : Visibility.Collapsed;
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

        var progressMs = (positionSeconds + _state.OffsetSeconds) * 1000;
        var activeIndex = LyricsParser.ActiveIndex(doc.Lines, progressMs);

        if (_activeIndex != activeIndex)
        {
            for (var index = 0; index < _rows.Count; index++)
            {
                _rows[index].SetActive(index == activeIndex);
            }

            _activeIndex = activeIndex;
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

    private void OnLinesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection || Lines.SelectedItem is not LyricRowItem row || row.TimeMs is not { } timeMs)
        {
            return;
        }

        SeekToLyricRequested?.Invoke(timeMs);
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        CloseRequested?.Invoke();
    }

    private void OnBackdropClick(object sender, MouseButtonEventArgs e)
    {
        CloseRequested?.Invoke();
    }

    private void OnStageClick(object sender, RoutedEventArgs e)
    {
        StageRequested?.Invoke();
    }

    private void OnImportClick(object sender, RoutedEventArgs e)
    {
        ImportRequested?.Invoke();
    }

    private void OnRemoveLocalClick(object sender, RoutedEventArgs e)
    {
        RemoveLocalRequested?.Invoke();
    }

    private void OnOffsetBackClick(object sender, RoutedEventArgs e)
    {
        OffsetStepRequested?.Invoke(-0.5);
    }

    private void OnOffsetForwardClick(object sender, RoutedEventArgs e)
    {
        OffsetStepRequested?.Invoke(0.5);
    }

    private void OnFollowClick(object sender, RoutedEventArgs e)
    {
        _following = true;
        FollowButton.Visibility = Visibility.Collapsed;
        if (_activeIndex >= 0 && _activeIndex < _rows.Count)
        {
            if (LyricScroll.CenterRow(Lines, _activeIndex, animate: true))
            {
                _centeredIndex = _activeIndex;
                return;
            }
        }

        _centeredIndex = -1;
        if (_snapshot is { } snapshot)
        {
            Update(_state, snapshot);
        }
    }

    private void OnLinesWheel(object sender, MouseWheelEventArgs e)
    {
        LyricScroll.CancelScroll(Lines);
        _following = false;
        FollowButton.Visibility = _state.Doc is { Synced: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLinesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.PageUp or Key.PageDown)
        {
            LyricScroll.CancelScroll(Lines);
            _following = false;
        }
    }
}
