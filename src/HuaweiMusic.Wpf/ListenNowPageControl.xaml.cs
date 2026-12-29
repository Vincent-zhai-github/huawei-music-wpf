using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public partial class ListenNowPageControl : PageControl
{
    public static readonly DependencyProperty LyricsTextAlignmentProperty = DependencyProperty.Register(
        nameof(LyricsTextAlignment),
        typeof(TextAlignment),
        typeof(ListenNowPageControl),
        new PropertyMetadata(TextAlignment.Left));

    public TextAlignment LyricsTextAlignment
    {
        get => (TextAlignment)GetValue(LyricsTextAlignmentProperty);
        set => SetValue(LyricsTextAlignmentProperty, value);
    }

    private const int PrefetchThreshold = 2;

    private readonly HashSet<string> _fmTrackIds = new(StringComparer.Ordinal);
    private readonly List<string> _playedIds = new();
    private readonly List<string> _collectedIds = new();
    private readonly List<string> _canceledIds = new();
    private readonly List<string> _dislikedIds = new();
    private readonly ObservableCollection<LyricRowItem> _lyricRows = new();

    private IReadOnlyList<Track> _cachedFmTracks = Array.Empty<Track>();
    private int _cachedFmIndex;
    private bool _fmActive;
    private bool _fetching;
    private int _generation;

    public bool IsFmActive => _fmActive;

    public event Action<bool>? FmActiveChanged;

    private LyricsViewState? _lyricsState;
    private string? _lyricsDocTrackId;
    private LyricsDoc? _lyricsDocRef;
    private int _activeLyricIndex = -1;
    private int _centeredLyricIndex = -1;
    private bool _followingLyrics = true;
    private bool _karaokeRunning;
    private bool _suppressLyricSelect;

    public ListenNowPageControl()
    {
        InitializeComponent();
        LyricsList.ItemsSource = _lyricRows;
        IsVisibleChanged += (_, _) => OnVisibilityChanged();
    }

    private void OnVisibilityChanged()
    {
        if (IsVisible && Ctx != null)
        {
            var snapshot = Ctx.Playback.Snapshot();
            if (snapshot.IsPrivateFm)
            {
                RenderSnapshot(snapshot);
                RenderLyrics(Ctx.Lyrics, snapshot);
            }
            else if (_cachedFmTracks.Count > 0)
            {
                RenderCachedFmTrack();
            }
        }

        SyncKaraokeLoop();
    }

    protected override void OnAttached()
    {
        Ctx!.Playback.SnapshotChanged += OnPlaybackSnapshot;
        Ctx.LyricsChanged += OnLyricsChanged;
        Ctx.FavoriteChanged += OnFavoriteChanged;
        Ctx.Settings.Changed += OnSettingsChanged;
        SyncLyricsAlignment();
    }

    public void RestoreFmSession(IReadOnlyList<Track> tracks)
    {
        foreach (var track in tracks)
        {
            if (!string.IsNullOrWhiteSpace(track.Id))
            {
                _fmTrackIds.Add(track.Id);
            }
        }

        _cachedFmTracks = tracks.ToArray();
        _cachedFmIndex = 0;
        SetFmActive(true);
    }

    public void Activate()
    {
        if (Ctx == null)
        {
            return;
        }

        var snapshot = Ctx.Playback.Snapshot();
        if (snapshot.IsPrivateFm)
        {
            SetFmActive(true);
            CacheFmState(snapshot);
            RenderSnapshot(snapshot);
            RenderLyrics(Ctx.Lyrics, snapshot);
            SyncKaraokeLoop();
            CheckPrefetch(snapshot);
            return;
        }

        if (_fetching)
        {
            return;
        }

        if (_cachedFmTracks.Count > 0)
        {
            RenderCachedFmTrack();
            return;
        }

        _ = StartStreamAsync(initial: true);
    }

    public void ResetAccount()
    {
        _generation += 1;
        SetFmActive(false);
        _fetching = false;
        _cachedFmTracks = Array.Empty<Track>();
        _cachedFmIndex = 0;
        _fmTrackIds.Clear();
        _playedIds.Clear();
        _collectedIds.Clear();
        _canceledIds.Clear();
        _dislikedIds.Clear();
        _lyricsState = null;
        _lyricsDocTrackId = null;
        _lyricsDocRef = null;
        _activeLyricIndex = -1;
        _centeredLyricIndex = -1;
        _followingLyrics = true;
        _lyricRows.Clear();
        StopKaraoke();
        Cover.SourceUrl = null;
        TrackTitleText.Text = "现在就听";
        TrackArtistText.Text = "个性化私人漫游";
        TrackAlbumText.Text = string.Empty;
        StatusText.Text = "准备开启私人漫游…";
        LyricsEmptyText.Text = "开始播放后显示歌词";
        LyricsEmptyText.Visibility = Visibility.Visible;
        UpdateActionButtons(null);
    }

    private void SetFmActive(bool active)
    {
        if (_fmActive == active)
        {
            return;
        }

        _fmActive = active;
        FmActiveChanged?.Invoke(active);
    }

    private async Task StartStreamAsync(bool initial)
    {
        if (Ctx == null)
        {
            return;
        }

        var generation = ++_generation;
        _fetching = true;
        SetStatus("正在为你挑选歌曲…");
        UpdateActionButtons(Ctx.Playback.Snapshot());
        try
        {
            if (!await EnsureDeviceBoundAsync(generation).ConfigureAwait(true))
            {
                return;
            }

            var result = await Ctx.Music.GetPrivateFmAsync(initial, BuildFeedback()).ConfigureAwait(true);
            if (generation != _generation)
            {
                return;
            }

            if (!result.Ok || result.Value == null)
            {
                SetStatus("获取推荐失败，请点击播放重试");
                Ctx.Notice(result.Error!.Message);
                return;
            }

            var playable = FilterIncoming(result.Value.Tracks, excludeQueue: false);
            if (playable.Count == 0)
            {
                SetStatus("暂未获取到可播放的推荐歌曲，请稍后重试");
                return;
            }

            foreach (var track in playable)
            {
                _fmTrackIds.Add(track.Id);
            }

            _cachedFmTracks = playable.ToArray();
            _cachedFmIndex = 0;
            SetFmActive(true);
            await Ctx.Playback.PlayAsync(playable, 0, isPrivateFm: true).ConfigureAwait(true);
            if (generation != _generation)
            {
                return;
            }

            var snapshot = Ctx.Playback.Snapshot();
            RenderSnapshot(snapshot);
            RenderLyrics(Ctx.Lyrics, snapshot);
            SyncKaraokeLoop();
        }
        finally
        {
            if (generation == _generation)
            {
                _fetching = false;
                UpdateActionButtons(Ctx?.Playback.Snapshot());
            }
        }
    }

    private async Task PrefetchNextBatchAsync()
    {
        if (Ctx == null || _fetching || !_fmActive)
        {
            return;
        }

        var generation = _generation;
        _fetching = true;
        UpdateStatusText();
        try
        {
            var result = await Ctx.Music.GetPrivateFmAsync(initial: false, BuildFeedback()).ConfigureAwait(true);
            if (generation != _generation || !_fmActive)
            {
                return;
            }

            if (!result.Ok || result.Value == null)
            {
                return;
            }

            var fresh = FilterIncoming(result.Value.Tracks, excludeQueue: true);
            if (fresh.Count == 0)
            {
                return;
            }

            foreach (var track in fresh)
            {
                _fmTrackIds.Add(track.Id);
            }

            await Ctx.Playback.AppendTracksSilentlyAsync(fresh).ConfigureAwait(true);
        }
        finally
        {
            if (generation == _generation)
            {
                _fetching = false;
                var snapshot = Ctx?.Playback.Snapshot();
                if (snapshot != null)
                {
                    RenderSnapshot(snapshot);
                }
            }
        }
    }

    private async Task<bool> EnsureDeviceBoundAsync(int generation)
    {
        if (Ctx == null)
        {
            return false;
        }

        if (Ctx.Auth.CurrentSession is { } current && string.IsNullOrWhiteSpace(current.DeviceId))
        {
            var upgraded = await Ctx.Auth.RefreshAsync(forceExpired: true).ConfigureAwait(true);
            if (generation != _generation)
            {
                return false;
            }

            if (!upgraded.Ok || string.IsNullOrWhiteSpace(Ctx.Auth.CurrentSession?.DeviceId))
            {
                SetStatus("当前会话未绑定设备标识，请重新扫码登录");
                Ctx.Notice("当前登录会话未绑定设备标识，请重新扫码登录以同步现在就听推荐。");
                return false;
            }
        }

        return true;
    }

    private List<Track> FilterIncoming(IReadOnlyList<Track> tracks, bool excludeQueue)
    {
        var disliked = new HashSet<string>(_dislikedIds, StringComparer.Ordinal);
        var inQueue = excludeQueue && Ctx != null
            ? new HashSet<string>(Ctx.Playback.Snapshot().Queue.Select(t => t.Id), StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<Track>();
        foreach (var track in tracks)
        {
            if (track.Available
                && !disliked.Contains(track.Id)
                && !inQueue.Contains(track.Id)
                && seen.Add(track.Id))
            {
                list.Add(track);
            }
        }

        return list;
    }

    private PrivateFmFeedback BuildFeedback()
    {
        return new PrivateFmFeedback(
            Play: _playedIds.ToArray(),
            Collect: _collectedIds.ToArray(),
            Cancel: _canceledIds.ToArray(),
            Dislike: _dislikedIds.ToArray());
    }

    private static void RecordBounded(List<string> bucket, string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId))
        {
            return;
        }

        if (bucket.Count > 0 && string.Equals(bucket[^1], trackId, StringComparison.Ordinal))
        {
            return;
        }

        bucket.Add(trackId);
        if (bucket.Count > 50)
        {
            bucket.RemoveRange(0, bucket.Count - 50);
        }
    }

    private void OnPlaybackSnapshot(PlaybackSnapshot snapshot)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            SetFmActive(snapshot.IsPrivateFm);
            if (snapshot.IsPrivateFm && snapshot.Track != null)
            {
                CacheFmState(snapshot);
                RecordBounded(_playedIds, snapshot.Track.Id);
                CheckPrefetch(snapshot);
            }

            if (IsVisible)
            {
                if (snapshot.IsPrivateFm)
                {
                    RenderSnapshot(snapshot);
                }
                else if (_cachedFmTracks.Count > 0)
                {
                    RenderCachedFmTrack();
                }

                SyncKaraokeLoop();
            }
        });
    }

    private void OnLyricsChanged(LyricsViewState state)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            _lyricsState = state;
            if (IsVisible && Ctx != null)
            {
                var snapshot = Ctx.Playback.Snapshot();
                if (snapshot.IsPrivateFm)
                {
                    RenderLyrics(state, snapshot);
                }
            }
        });
    }

    private void OnFavoriteChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            if (IsVisible && Ctx != null)
            {
                var snapshot = Ctx.Playback.Snapshot();
                var track = snapshot.IsPrivateFm
                    ? snapshot.Track
                    : _cachedFmTracks.Count > 0
                        ? _cachedFmTracks[Math.Clamp(_cachedFmIndex, 0, _cachedFmTracks.Count - 1)]
                        : null;
                UpdateFavoriteVisual(track);
            }
        });
    }

    private void CheckPrefetch(PlaybackSnapshot snapshot)
    {
        if (!_fmActive || _fetching || snapshot.OrderCount <= 0 || snapshot.Cursor < 0)
        {
            return;
        }

        var remaining = snapshot.OrderCount - 1 - snapshot.Cursor;
        if (remaining <= PrefetchThreshold)
        {
            _ = PrefetchNextBatchAsync();
        }
    }

    private void RenderSnapshot(PlaybackSnapshot snapshot)
    {
        var track = snapshot.Track;
        Cover.SourceUrl = track?.CoverUrl;
        TrackTitleText.Text = track?.Title ?? "现在就听";
        TrackArtistText.Text = track != null ? FormatArtists(track.Artists) : "个性化私人漫游";
        TrackAlbumText.Text = track?.Album?.Title ?? string.Empty;
        TrackAlbumText.Visibility = string.IsNullOrWhiteSpace(TrackAlbumText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        PlayPauseIcon.Text = snapshot.Playing ? "\uE769" : "\uE768";
        PlayPauseText.Text = snapshot.Playing ? "暂停" : "播放";
        UpdateFavoriteVisual(track);
        UpdateActionButtons(snapshot);
        UpdateStatusText();
    }

    private void UpdateFavoriteVisual(Track? track)
    {
        var favorited = track != null && Ctx?.FavoriteOf(track.Id) == true;
        FavoriteIcon.Text = favorited ? "\uEB52" : "\uEB51";
        if (favorited)
        {
            FavoriteIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        }
        else
        {
            FavoriteIcon.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private void UpdateActionButtons(PlaybackSnapshot? snapshot)
    {
        var hasTrack = snapshot?.Track != null;
        DislikeButton.IsEnabled = hasTrack && !_fetching;
        PlayPauseButton.IsEnabled = hasTrack || !_fetching;
        NextButton.IsEnabled = hasTrack && !_fetching;
        FavoriteButton.IsEnabled = hasTrack;
    }

    private void UpdateStatusText()
    {
        if (_fetching)
        {
            StatusText.Text = _fmActive ? "正在自动续拉下一批推荐…" : "正在为你挑选歌曲…";
            return;
        }

        StatusText.Text = _fmActive
            ? "私人漫游中 · 无限连播"
            : "当前未处于私人漫游";
    }

    private void SetStatus(string text)
    {
        StatusText.Text = text;
    }

    private void RenderLyrics(LyricsViewState state, PlaybackSnapshot snapshot)
    {
        _lyricsState = state;
        var track = snapshot.Track;
        if (track == null)
        {
            ClearLyrics("开始播放后显示歌词");
            return;
        }

        if (state.TrackId != track.Id || state.Status == LyricsStatus.Loading)
        {
            ClearLyrics("正在加载歌词…");
            return;
        }

        if (state.Status == LyricsStatus.Error)
        {
            ClearLyrics(state.ErrorMessage ?? "歌词加载失败");
            return;
        }

        var doc = state.Doc;
        if (doc == null || doc.Lines.Count == 0)
        {
            ClearLyrics("暂无歌词");
            return;
        }

        if (doc.Lines.Count == 1)
        {
            var only = doc.Lines[0].Text.Trim();
            ClearLyrics(only.Length > 0 ? only : "暂无歌词");
            return;
        }

        if (_lyricsDocTrackId != track.Id || !ReferenceEquals(_lyricsDocRef, doc))
        {
            _suppressLyricSelect = true;
            try
            {
                _lyricRows.Clear();
                for (var i = 0; i < doc.Lines.Count; i++)
                {
                    _lyricRows.Add(new LyricRowItem(doc.Lines[i], stage: true, LyricsParser.LineEndMs(doc.Lines, i)));
                }
            }
            finally
            {
                _suppressLyricSelect = false;
            }

            _lyricsDocTrackId = track.Id;
            _lyricsDocRef = doc;
            _activeLyricIndex = -1;
            _centeredLyricIndex = -1;
            _followingLyrics = true;
        }

        LyricsEmptyText.Visibility = Visibility.Collapsed;
        LyricsList.Visibility = Visibility.Visible;
        UpdateLyricHighlight();
        SyncKaraokeLoop();
    }

    private void ClearLyrics(string message)
    {
        _lyricsDocTrackId = null;
        _lyricsDocRef = null;
        _activeLyricIndex = -1;
        _centeredLyricIndex = -1;
        _followingLyrics = true;
        _lyricRows.Clear();
        StopKaraoke();
        LyricsList.Visibility = Visibility.Collapsed;
        LyricsEmptyText.Text = message;
        LyricsEmptyText.Visibility = Visibility.Visible;
    }

    private void SyncKaraokeLoop()
    {
        var snapshot = Ctx?.Playback.Snapshot();
        var shouldRun = IsVisible
            && snapshot is { IsPrivateFm: true, Playing: true, Buffering: false }
            && _lyricsDocRef is { Synced: true }
            && _lyricRows.Count > 0;
        if (shouldRun)
        {
            StartKaraoke();
        }
        else
        {
            StopKaraoke();
        }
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
        if (!IsVisible || Ctx == null)
        {
            StopKaraoke();
            return;
        }

        UpdateLyricHighlight();
    }

    private void UpdateLyricHighlight()
    {
        if (Ctx == null || _lyricsDocRef is not { Synced: true } doc || _lyricRows.Count == 0)
        {
            StopKaraoke();
            return;
        }

        var offsetSeconds = _lyricsState?.OffsetSeconds ?? 0;
        var timeMs = (Ctx.Playback.SamplePosition() + offsetSeconds) * 1000;
        var nextIndex = LyricsParser.ActiveIndex(doc.Lines, timeMs);
        if (nextIndex >= _lyricRows.Count)
        {
            nextIndex = _lyricRows.Count - 1;
        }

        if (nextIndex != _activeLyricIndex)
        {
            var animateRow = _activeLyricIndex >= 0 && nextIndex >= 0;
            for (var index = 0; index < _lyricRows.Count; index++)
            {
                _lyricRows[index].SetActive(index == nextIndex);
            }

            _activeLyricIndex = nextIndex;
            if (animateRow)
            {
                AnimateActiveRow(nextIndex);
            }
        }

        if (_followingLyrics && nextIndex >= 0 && nextIndex < _lyricRows.Count && nextIndex != _centeredLyricIndex)
        {
            var item = _lyricRows[nextIndex];
            if (!ReferenceEquals(LyricsList.SelectedItem, item))
            {
                _suppressLyricSelect = true;
                try
                {
                    LyricsList.SelectedItem = item;
                }
                finally
                {
                    _suppressLyricSelect = false;
                }
            }

            LyricsList.UpdateLayout();
            var animate = _centeredLyricIndex >= 0;
            if (LyricScroll.CenterRow(LyricsList, nextIndex, animate))
            {
                _centeredLyricIndex = nextIndex;
            }
            else
            {
                var capturedDoc = doc;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    if (!ReferenceEquals(_lyricsDocRef, capturedDoc) || nextIndex >= _lyricRows.Count)
                    {
                        return;
                    }

                    LyricsList.UpdateLayout();
                    if (_followingLyrics && LyricScroll.CenterRow(LyricsList, nextIndex, animate: false))
                    {
                        _centeredLyricIndex = nextIndex;
                    }
                });
            }
        }

        if (_activeLyricIndex >= 0 && _activeLyricIndex < _lyricRows.Count)
        {
            var row = _lyricRows[_activeLyricIndex];
            row.ProgressMs = row.HasSegments ? timeMs : -1;
        }
    }

    private void AnimateActiveRow(int index)
    {
        if (LyricsList.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement container)
        {
            return;
        }

        var originX = LyricsTextAlignment == TextAlignment.Center ? 0.5 : 0.0;
        if (container.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            container.RenderTransform = scale;
        }

        container.RenderTransformOrigin = new Point(originX, 0.5);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var scaleDuration = TimeSpan.FromMilliseconds(300);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.76, 1.0, scaleDuration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.76, 1.0, scaleDuration) { EasingFunction = ease });
        container.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    private void OnLyricsWheel(object sender, MouseWheelEventArgs e)
    {
        _followingLyrics = false;
    }

    private void CacheFmState(PlaybackSnapshot snapshot)
    {
        if (snapshot.Queue.Count == 0)
        {
            return;
        }

        _cachedFmTracks = snapshot.Queue.ToArray();
        if (snapshot.Order != null && snapshot.Cursor >= 0 && snapshot.Cursor < snapshot.Order.Count)
        {
            _cachedFmIndex = Math.Clamp(snapshot.Order[snapshot.Cursor], 0, _cachedFmTracks.Count - 1);
        }
        else
        {
            _cachedFmIndex = Math.Clamp(_cachedFmIndex, 0, _cachedFmTracks.Count - 1);
        }
    }

    private void RenderCachedFmTrack()
    {
        if (_cachedFmTracks.Count == 0)
        {
            return;
        }

        var track = _cachedFmTracks[Math.Clamp(_cachedFmIndex, 0, _cachedFmTracks.Count - 1)];
        Cover.SourceUrl = track.CoverUrl;
        TrackTitleText.Text = track.Title;
        TrackArtistText.Text = FormatArtists(track.Artists);
        TrackAlbumText.Text = track.Album?.Title ?? string.Empty;
        TrackAlbumText.Visibility = string.IsNullOrWhiteSpace(TrackAlbumText.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        PlayPauseIcon.Text = "\uE768";
        PlayPauseText.Text = "播放";
        UpdateFavoriteVisual(track);
        DislikeButton.IsEnabled = !_fetching;
        PlayPauseButton.IsEnabled = !_fetching;
        NextButton.IsEnabled = !_fetching;
        FavoriteButton.IsEnabled = true;
        StatusText.Text = "点击播放继续私人漫游";
        ClearLyrics("点击播放后显示歌词");
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null)
        {
            return;
        }

        var snapshot = Ctx.Playback.Snapshot();
        if (!snapshot.IsPrivateFm)
        {
            if (_cachedFmTracks.Count > 0)
            {
                var index = Math.Clamp(_cachedFmIndex, 0, _cachedFmTracks.Count - 1);
                SetFmActive(true);
                _ = Ctx.Playback.PlayAsync(_cachedFmTracks, index, isPrivateFm: true);
                return;
            }

            _ = StartStreamAsync(initial: true);
            return;
        }

        if (snapshot.Track == null)
        {
            _ = StartStreamAsync(initial: true);
            return;
        }

        Ctx.Playback.Toggle();
    }

    private async void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null)
        {
            return;
        }

        var snapshot = Ctx.Playback.Snapshot();
        if (!snapshot.IsPrivateFm)
        {
            if (_cachedFmTracks.Count > 0)
            {
                var nextIndex = _cachedFmIndex + 1;
                if (nextIndex < _cachedFmTracks.Count)
                {
                    _cachedFmIndex = nextIndex;
                    SetFmActive(true);
                    await Ctx.Playback.PlayAsync(_cachedFmTracks, nextIndex, isPrivateFm: true).ConfigureAwait(true);
                    return;
                }
            }

            await StartStreamAsync(initial: false).ConfigureAwait(true);
            return;
        }

        var remaining = snapshot.OrderCount > 0 && snapshot.Cursor >= 0
            ? snapshot.OrderCount - 1 - snapshot.Cursor
            : 0;
        if (_fmActive && remaining <= 0)
        {
            await StartStreamAsync(initial: false).ConfigureAwait(true);
            return;
        }

        Ctx.Playback.GoNext();
    }

    private async void OnDislikeClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null)
        {
            return;
        }

        var snapshot = Ctx.Playback.Snapshot();
        if (!snapshot.IsPrivateFm)
        {
            if (_cachedFmTracks.Count > 0)
            {
                var idx = Math.Clamp(_cachedFmIndex, 0, _cachedFmTracks.Count - 1);
                RecordBounded(_dislikedIds, _cachedFmTracks[idx].Id);
                var next = _cachedFmTracks.Where((_, i) => i != idx).ToArray();
                _cachedFmTracks = next;
                if (next.Length > 0)
                {
                    _cachedFmIndex = Math.Min(idx, next.Length - 1);
                    SetFmActive(true);
                    await Ctx.Playback.PlayAsync(next, _cachedFmIndex, isPrivateFm: true).ConfigureAwait(true);
                    return;
                }
            }

            await StartStreamAsync(initial: false).ConfigureAwait(true);
            return;
        }

        var track = snapshot.Track;
        if (track == null)
        {
            return;
        }

        RecordBounded(_dislikedIds, track.Id);
        var remaining = snapshot.OrderCount > 0 && snapshot.Cursor >= 0
            ? snapshot.OrderCount - 1 - snapshot.Cursor
            : 0;
        if (remaining <= 0)
        {
            await StartStreamAsync(initial: false).ConfigureAwait(true);
            return;
        }

        if (snapshot.Order != null && snapshot.Cursor >= 0 && snapshot.Cursor < snapshot.Order.Count)
        {
            var queueIndex = snapshot.Order[snapshot.Cursor];
            await Ctx.Playback.RemoveFromQueueAsync(queueIndex).ConfigureAwait(true);
        }
        else
        {
            Ctx.Playback.GoNext();
        }
    }

    private async void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null)
        {
            return;
        }

        var snapshot = Ctx.Playback.Snapshot();
        var track = snapshot.IsPrivateFm
            ? snapshot.Track
            : _cachedFmTracks.Count > 0
                ? _cachedFmTracks[Math.Clamp(_cachedFmIndex, 0, _cachedFmTracks.Count - 1)]
                : null;
        if (track == null)
        {
            return;
        }

        var target = Ctx.FavoriteOf(track.Id) != true;
        await Ctx.ToggleFavoriteAsync(track, target).ConfigureAwait(true);
        if (Ctx.FavoriteOf(track.Id) == target)
        {
            RecordBounded(target ? _collectedIds : _canceledIds, track.Id);
        }
    }

    private static string FormatArtists(IReadOnlyList<ArtistRef> artists)
    {
        if (artists.Count == 0)
        {
            return "未知艺人";
        }

        return string.Join(" / ", artists.Select(artist => artist.Name));
    }

    private void OnSettingsChanged()
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        Dispatcher.BeginInvoke(SyncLyricsAlignment);
    }

    private void SyncLyricsAlignment()
    {
        var alignment = Ctx?.Settings.Current.ListenNowLyricsAlignment ?? LyricsAlignment.Left;
        var center = alignment == LyricsAlignment.Center;
        LyricsTextAlignment = center ? TextAlignment.Center : TextAlignment.Left;
        LyricsAlignIcon.Text = center ? "\uE8E3" : "\uE8E4";
        LyricsAlignButton.ToolTip = center
            ? "歌词当前居中对齐（点击切换为靠左对齐）"
            : "歌词当前靠左对齐（点击切换为居中对齐）";
    }

    private void OnLyricsAlignClick(object sender, RoutedEventArgs e)
    {
        if (Ctx == null)
        {
            return;
        }

        var next = Ctx.Settings.Current.ListenNowLyricsAlignment == LyricsAlignment.Center
            ? LyricsAlignment.Left
            : LyricsAlignment.Center;
        _ = Ctx.Settings.UpdateAsync(settings => settings with { ListenNowLyricsAlignment = next });
    }

    private void OnLyricsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLyricSelect || Ctx == null || LyricsList.SelectedItem is not LyricRowItem row)
        {
            return;
        }

        _suppressLyricSelect = true;
        LyricsList.SelectedIndex = -1;
        _suppressLyricSelect = false;
        _followingLyrics = true;
        _centeredLyricIndex = -1;
        if (row.TimeMs is { } timeMs && _lyricsState != null)
        {
            Ctx.Playback.Seek(Math.Max(0, timeMs / 1000.0 - _lyricsState.OffsetSeconds));
        }
    }
}
