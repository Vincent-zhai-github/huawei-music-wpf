using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Media.Imaging;
using HuaweiMusic.Core;
using Windows.Media;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;

namespace HuaweiMusic.Wpf;

public sealed record PlaybackSnapshot(
    bool Playing,
    bool Buffering,
    double PositionSeconds,
    double DurationSeconds,
    Quality? ActualQuality,
    Track? Track,
    IReadOnlyList<Track> Queue,
    int Cursor,
    int OrderCount,
    IReadOnlyList<int>? Order = null,
    bool IsPrivateFm = false);

public sealed class PlaybackService : IDisposable
{
    private readonly Func<MusicSession?> _sessionProvider;
    private readonly string _dataDirectory;
    private const int ThumbnailMaxBytes = 2_000_000;
    private readonly HttpClient _coverHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly HttpClient _streamHttp = new(new SocketsHttpHandler
    {
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };
    private readonly MediaPlayer _player = new();
    private readonly AppSettingsController _settingsController;
    private readonly AudioOutputService _audioOutput;

    private IReadOnlyList<Track> _queue = Array.Empty<Track>();
    private IReadOnlyList<int> _order = Array.Empty<int>();
    private int _cursor = -1;
    private bool _isPrivateFm;
    private IReadOnlyList<int> _playHistory = Array.Empty<int>();

    private int _generation;
    private int _activeGeneration = -1;
    private string? _activeSource;
    private bool _sourceFailed;
    private double? _pendingSeek;
    private double? _resumeTarget;
    private double? _restoredPosition;
    private int _mediaRetryCount;
    private bool _usedInitialSeek;
    private bool _mutedForPendingSeek;
    private Quality? _qualityOverride;
    private IReadOnlyList<Quality> _availableQualities = Array.Empty<Quality>();
    private int _consecutiveFailures;
    private bool _hasFault;
    private Playback? _activePlayback;
    private Quality _requestedQuality;
    private Quality _effectiveQuality;
    private bool _substituted;
    private bool _startMessagePending;

    private bool _isPlaying;
    private bool _isBuffering;
    private double _listenSeconds;
    private double _lastListenAt;
    private double _lastKnownPosition;
    private double _lastKnownDuration;
    private double _sampledRawPos = double.NaN;
    private long _sampledAtTicks;
    private double _lastSampledReturn = double.NaN;
    private readonly object _seekDriftGate = new();
    private FlacHttpRandomAccessStream? _activeFlacStream;
    private int _seekEpoch;
    private double _positionDriftSeconds;
    private double _seekTargetSeconds;
    private double _seekDetectedFrameSeconds = double.NaN;
    private double _seekCompletedReportedSeconds = double.NaN;
    private bool _historyReported;

    private long _lastSaveAt = Environment.TickCount64;
    private readonly object _saveGate = new();
    private CancellationTokenSource? _saveDelay;
    private double _lastAudibleVolume = 0.85;
    private double? _systemVolume;
    private string? _systemSessionId;
    private bool _systemVolumeApplied;
    private string? _outputDeviceId;
    private long _systemVolumeHoldUntil;
    private bool _disposed;
    private readonly Func<Exception, AppError?>? _expiredFailure;

    public event Action<string>? MessagePosted;

    public event Action<string>? ErrorPosted;

    public event Action<PlaybackSnapshot>? SnapshotChanged;

    public event Action<Track>? PlaybackStarted;

    public event Action<bool>? FaultChanged;

    public event Action<IReadOnlyList<AudioOutputService.OutputDeviceInfo>>? AudioDevicesChanged;

    public PlaybackService(Func<MusicSession?> sessionProvider, AppSettingsController settingsController, string dataDirectory, Func<Exception, AppError?>? expiredFailure = null)
    {
        _sessionProvider = sessionProvider;
        _settingsController = settingsController;
        _dataDirectory = dataDirectory;
        _expiredFailure = expiredFailure;
        _audioOutput = new AudioOutputService(_player);
        _audioOutput.DevicesChanged += devices => AudioDevicesChanged?.Invoke(devices);
        _audioOutput.TargetDeviceLost += OnOutputTargetLost;
        _player.AudioCategory = MediaPlayerAudioCategory.Media;
        _player.MediaOpened += OnMediaOpened;
        _player.MediaEnded += OnMediaEnded;
        _player.MediaFailed += OnMediaFailed;
        _player.CurrentStateChanged += OnCurrentStateChanged;
        _player.PlaybackSession.SeekCompleted += OnSeekCompleted;
        var controls = _player.SystemMediaTransportControls;
        controls.IsEnabled = true;
        controls.IsPlayEnabled = true;
        controls.IsPauseEnabled = true;
        controls.IsNextEnabled = true;
        controls.IsPreviousEnabled = true;
        var manager = _player.CommandManager;
        manager.NextBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        manager.PreviousBehavior.EnablingRule = MediaCommandEnablingRule.Always;
        manager.PlayReceived += (_, args) => { args.Handled = true; Toggle(); };
        manager.PauseReceived += (_, args) => { args.Handled = true; Toggle(); };
        manager.NextReceived += (_, args) => { args.Handled = true; GoNext(); };
        manager.PreviousReceived += (_, args) => { args.Handled = true; GoPrevious(); };
    }

    public AppSettings Settings => _settingsController.Current;

    public PlaybackSnapshot Snapshot() => new(
        _isPlaying,
        _isBuffering,
        _lastKnownPosition,
        _lastKnownDuration,
        _activePlayback?.ActualQuality,
        TrackAt(_cursor),
        _queue,
        _cursor,
        _order.Count,
        _order,
        _isPrivateFm);

    public bool HasFault => _hasFault;

    public bool IsPrivateFm => _isPrivateFm;

    public double SamplePosition()
    {
        if (_disposed || _activeSource == null || _sourceFailed)
        {
            _sampledRawPos = double.NaN;
            _lastSampledReturn = double.NaN;
            return _lastKnownPosition;
        }

        try
        {
            var raw = ApplyPositionDrift(_player.Position.TotalSeconds);
            if (!_isPlaying || _isBuffering)
            {
                _sampledRawPos = double.NaN;
                _lastSampledReturn = double.NaN;
                return raw;
            }

            var now = Stopwatch.GetTimestamp();
            if (double.IsNaN(_sampledRawPos) || Math.Abs(raw - _sampledRawPos) > 0.0005)
            {
                var backwardSeek = !double.IsNaN(_lastSampledReturn) && raw < _lastSampledReturn - 0.15;
                _sampledRawPos = raw;
                _sampledAtTicks = now;
                if (!backwardSeek && !double.IsNaN(_lastSampledReturn) && raw < _lastSampledReturn && _lastSampledReturn - raw < 0.15)
                {
                    return _lastSampledReturn;
                }

                _lastSampledReturn = raw;
                return raw;
            }

            var elapsed = Math.Clamp((now - _sampledAtTicks) / (double)Stopwatch.Frequency, 0, 0.25);
            var interpolated = raw + elapsed;
            if (!double.IsNaN(_lastSampledReturn) && interpolated < _lastSampledReturn && _lastSampledReturn - interpolated < 0.15)
            {
                return _lastSampledReturn;
            }

            _lastSampledReturn = interpolated;
            return interpolated;
        }
        catch
        {
            return _lastKnownPosition;
        }
    }

    public void RetryCurrent()
    {
        if (_disposed || _cursor < 0 || _order.Count == 0)
        {
            return;
        }

        _consecutiveFailures = 0;
        SetFault(false);
        _pendingSeek = null;
        _resumeTarget = null;
        ClearPendingSeekMute();
        _restoredPosition = null;
        _ = PlayAtAsync(_cursor);
    }

    public async Task InitializeAsync()
    {
        await _settingsController.LoadAsync().ConfigureAwait(false);
        _systemVolume = await SystemVolumeStore.LoadAsync(_dataDirectory).ConfigureAwait(false);
        _player.Volume = _settingsController.Current.Volume;
        var savedAudioOutput = _settingsController.Current.AudioOutput.DeviceId;
        var decision = await _audioOutput.InitializeAsync(savedAudioOutput).ConfigureAwait(false);
        _outputDeviceId = decision.EffectiveDeviceId;
        if (decision.ClearSavedDevice)
        {
            Log($"audio output fallback: saved device unavailable id={savedAudioOutput}");
            await SaveSettingsAsync(s => s.AudioOutput.DeviceId.Length == 0
                ? s
                : s with { AudioOutput = new AudioOutputSettings("", "") }).ConfigureAwait(false);
        }

        var saved = await QueueStore.LoadAsync(_dataDirectory).ConfigureAwait(false);
        if (saved is { Tracks.Count: > 0 })
        {
            _queue = saved.Tracks;
            var active = Math.Min(Math.Max(0, saved.Index), saved.Tracks.Count - 1);
            _order = _settingsController.Current.Shuffle
                ? QueueMath.BuildShuffleOrder(_queue.Count, active)
                : IdentityOrder(_queue.Count);
            _cursor = IndexOf(_order, active);
            if (_cursor < 0)
            {
                _cursor = 0;
            }

            _isPrivateFm = saved.IsPrivateFm;
            _lastKnownPosition = saved.PositionSeconds;
            _restoredPosition = saved.PositionSeconds > 1 ? saved.PositionSeconds : null;
            if (!_isPrivateFm)
            {
                MessagePosted?.Invoke($"已恢复上次队列（{saved.Tracks.Count} 首），点击播放继续。");
            }
        }

        Emit();
    }

    public async Task PlayAsync(IReadOnlyList<Track> tracks, int index, bool isPrivateFm = false)
    {
        if (tracks.Count == 0)
        {
            return;
        }

        var target = index >= 0 && index < tracks.Count ? tracks[index] : null;
        if (target != null && !target.Available)
        {
            ErrorPosted?.Invoke("该歌曲无版权，无法播放。");
            return;
        }

        var playable = tracks.Where(item => item.Available).ToList();
        if (playable.Count == 0)
        {
            ErrorPosted?.Invoke("没有可播放的歌曲（全部无版权）。");
            return;
        }

        var newIndex = target != null
            ? Math.Max(0, playable.FindIndex(item => ReferenceEquals(item, target)))
            : 0;
        var skipNote = target == null && playable.Count < tracks.Count
            ? $"{tracks.Count - playable.Count} 首无版权歌曲"
            : null;
        _pendingSeek = null;
        _resumeTarget = null;
        ClearPendingSeekMute();
        _restoredPosition = null;
        _playHistory = Array.Empty<int>();
        _consecutiveFailures = 0;
        SetFault(false);
        _isPrivateFm = isPrivateFm;
        _queue = playable;
        _order = _settingsController.Current.Shuffle
            ? QueueMath.BuildShuffleOrder(playable.Count, newIndex)
            : IdentityOrder(playable.Count);
        _cursor = IndexOf(_order, newIndex);
        if (_cursor < 0)
        {
            _cursor = 0;
        }

        await PlayAtAsync(_cursor, skipNote: skipNote).ConfigureAwait(false);
    }

    public void Toggle()
    {
        if (_order.Count == 0 || _disposed)
        {
            return;
        }

        if (_player.CurrentState == MediaPlayerState.Playing)
        {
            _player.Pause();
            return;
        }

        if (_activeSource == null || _sourceFailed)
        {
            var resumeAt = !_sourceFailed ? _restoredPosition : null;
            _restoredPosition = null;
            _ = PlayAtAsync(_cursor, resumeAt: resumeAt);
            return;
        }

        _restoredPosition = null;
        _player.Play();
    }

    public void GoNext()
    {
        if (_disposed)
        {
            return;
        }

        var step = QueueMath.StepCursor(_cursor, _order.Count, 1, RepeatMode.All);
        if (step.Stopped)
        {
            Log($"next stopped cursor={_cursor} order={_order.Count}");
            MessagePosted?.Invoke("播放队列为空。");
            return;
        }

        Log($"next cursor={_cursor} -> {step.Cursor} order={_order.Count} wrapped={step.Cursor < _cursor}");
        _pendingSeek = null;
        _resumeTarget = null;
        ClearPendingSeekMute();
        _restoredPosition = null;
        _ = PlayAtAsync(step.Cursor);
    }

    public void GoPrevious()
    {
        if (_disposed)
        {
            return;
        }

        if (_settingsController.Current.Shuffle && _playHistory.Count > 0)
        {
            var popped = QueueMath.PopPlayHistory(_playHistory);
            _playHistory = popped.History;
            if (popped.Cursor is { } target)
            {
                _pendingSeek = null;
                _restoredPosition = null;
                _ = PlayAtAsync(target, fromHistory: true);
                return;
            }
        }

        var step = QueueMath.StepCursor(_cursor, _order.Count, -1, _settingsController.Current.RepeatMode);
        if (step.Stopped)
        {
            Log($"prev stopped cursor={_cursor} order={_order.Count}");
            MessagePosted?.Invoke("已到队列开头。");
            return;
        }

        Log($"prev cursor={_cursor} -> {step.Cursor}");
        _pendingSeek = null;
        _resumeTarget = null;
        ClearPendingSeekMute();
        _restoredPosition = null;
        _ = PlayAtAsync(step.Cursor);
    }

    public async Task PlayNextAsync(Track track)
    {
        if (track == null || _disposed)
        {
            return;
        }

        if (!track.Available)
        {
            ErrorPosted?.Invoke("该歌曲无版权，无法加入播放。");
            return;
        }

        var plan = QueueMath.PlanPlayNext(_queue, _order, _cursor, track);
        if (plan == null)
        {
            return;
        }

        if (plan.Outcome == QueueMath.OutcomeCurrent)
        {
            MessagePosted?.Invoke("这首歌正在播放。");
            return;
        }

        _queue = plan.Queue;
        _order = plan.Order;
        _cursor = plan.Cursor;
        _playHistory = Array.Empty<int>();
        await SaveQueueAsync().ConfigureAwait(false);
        MessagePosted?.Invoke(plan.Outcome == QueueMath.OutcomeQueued
            ? $"已将「{track.Title}」排在队列最前，开始播放后即播放它。"
            : $"已将「{track.Title}」设为下一首播放。");
        Emit();
    }

    public async Task AddToQueueAsync(Track track)
    {
        if (track == null || _disposed)
        {
            return;
        }

        if (!track.Available)
        {
            ErrorPosted?.Invoke("该歌曲无版权，无法加入播放队列。");
            return;
        }

        if (_queue.Count == 0)
        {
            await PlayAsync(new[] { track }, 0).ConfigureAwait(false);
            return;
        }

        if (_queue.Any(item => item.Id == track.Id))
        {
            MessagePosted?.Invoke($"「{track.Title}」已在播放队列中。");
            return;
        }

        var nextQueue = new List<Track>(_queue) { track };
        var nextOrder = new List<int>(_order) { nextQueue.Count - 1 };
        _queue = nextQueue;
        _order = nextOrder;
        _playHistory = Array.Empty<int>();
        await SaveQueueAsync().ConfigureAwait(false);
        MessagePosted?.Invoke($"已将「{track.Title}」添加到播放队列末尾（共 {_queue.Count} 首）。");
        Emit();
    }

    public async Task<int> AppendTracksSilentlyAsync(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count == 0 || _disposed)
        {
            return 0;
        }

        var existing = new HashSet<string>(_queue.Select(item => item.Id), StringComparer.Ordinal);
        var toAdd = new List<Track>();
        foreach (var track in tracks)
        {
            if (track != null && track.Available && existing.Add(track.Id))
            {
                toAdd.Add(track);
            }
        }

        if (toAdd.Count == 0)
        {
            return 0;
        }

        if (_queue.Count == 0)
        {
            await PlayAsync(toAdd, 0).ConfigureAwait(false);
            return toAdd.Count;
        }

        var nextQueue = new List<Track>(_queue);
        var nextOrder = new List<int>(_order);
        foreach (var track in toAdd)
        {
            nextQueue.Add(track);
            nextOrder.Add(nextQueue.Count - 1);
        }

        _queue = nextQueue;
        _order = nextOrder;
        await SaveQueueAsync().ConfigureAwait(false);
        Emit();
        return toAdd.Count;
    }

    public async Task RemoveFromQueueAsync(int queueIndex)
    {
        if (_disposed || queueIndex < 0 || queueIndex >= _queue.Count)
        {
            return;
        }

        var track = _queue[queueIndex];
        var plan = QueueMath.PlanRemoveTrack(_queue, _order, _cursor, queueIndex);
        if (plan == null)
        {
            return;
        }

        _queue = plan.Queue;
        _order = plan.Order;
        _cursor = plan.Cursor;
        _playHistory = Array.Empty<int>();
        if (plan.Outcome == QueueMath.OutcomeActive)
        {
            _generation += 1;
            _activeGeneration = _generation;
            _activeSource = null;
            _activePlayback = null;
            _sourceFailed = false;
            _startMessagePending = false;
            _restoredPosition = null;
            if (plan.Cursor >= 0)
            {
                await SaveQueueAsync().ConfigureAwait(false);
                Emit(false, true);
                await PlayAtAsync(plan.Cursor).ConfigureAwait(false);
                return;
            }

            _pendingSeek = null;
            _resumeTarget = null;
            ClearPendingSeekMute();
            _lastKnownPosition = 0;
            _lastKnownDuration = 0;
            _listenSeconds = 0;
            _lastListenAt = 0;
            _historyReported = false;
            _player.Pause();
            _player.Source = null;
            DetachActiveFlacStream();
            ResetSeekDrift();
            await SaveQueueAsync().ConfigureAwait(false);
            MessagePosted?.Invoke("已移除正在播放的歌曲，队列已空，播放停止。");
            Emit(false, false);
            return;
        }

        await SaveQueueAsync().ConfigureAwait(false);
        MessagePosted?.Invoke($"已从播放队列移除「{track.Title}」。");
        Emit();
    }

    public async Task ClearUpcomingAsync()
    {
        if (_disposed || _cursor < 0 || _order.Count == 0)
        {
            return;
        }

        var keep = _cursor + 1;
        if (keep >= _order.Count)
        {
            MessagePosted?.Invoke("队列中没有待播歌曲。");
            return;
        }

        var removed = _order.Count - keep;
        var nextQueue = new List<Track>(keep);
        for (var position = 0; position < keep; position++)
        {
            var queueIndex = _order[position];
            if (queueIndex >= 0 && queueIndex < _queue.Count)
            {
                nextQueue.Add(_queue[queueIndex]);
            }
        }

        _queue = nextQueue;
        _order = IdentityOrder(nextQueue.Count);
        _cursor = nextQueue.Count - 1;
        _playHistory = Array.Empty<int>();
        await SaveQueueAsync().ConfigureAwait(false);
        MessagePosted?.Invoke($"已清空 {removed} 首待播歌曲。");
        Emit();
    }

    public Task SelectQueueIndexAsync(int queueIndex)
    {
        if (_disposed)
        {
            return Task.CompletedTask;
        }

        _restoredPosition = null;
        var position = IndexOf(_order, queueIndex);
        return PlayAtAsync(position < 0 ? 0 : position);
    }

    public void Seek(double seconds)
    {
        if (_lastKnownDuration <= 0 || _activeSource == null || _sourceFailed)
        {
            return;
        }

        var target = Math.Max(0, Math.Min(seconds, _lastKnownDuration));
        ArmSeekDriftCalibration(target);
        _player.Position = TimeSpan.FromSeconds(target);
        _lastListenAt = target;
        _lastKnownPosition = target;
        Emit();
    }

    public void Tick()
    {
        if (_disposed)
        {
            return;
        }

        TrackSystemVolume();

        if (_activeSource == null || _sourceFailed)
        {
            return;
        }

        double position;
        try
        {
            position = ApplyPositionDrift(_player.Position.TotalSeconds);
        }
        catch
        {
            return;
        }

        _lastKnownPosition = position;
        var delta = position - _lastListenAt;
        if (delta > 0 && delta < 5)
        {
            _listenSeconds += delta;
        }

        _lastListenAt = position;
        ReportPlayback();
        SchedulePositionSave();
        Emit();
    }

    public async Task SetAudioOutputAsync(string? deviceId, string deviceName)
    {
        if (_disposed)
        {
            return;
        }

        if (!await _audioOutput.SetTargetAsync(deviceId).ConfigureAwait(false))
        {
            ErrorPosted?.Invoke("切换输出设备失败，设备可能已断开。");
            return;
        }

        _outputDeviceId = deviceId;
        if (!await SaveSettingsAsync(s => s.AudioOutput.DeviceId == (deviceId ?? "")
            ? s
            : s with { AudioOutput = new AudioOutputSettings(deviceId ?? "", deviceName ?? "") })
                .ConfigureAwait(false))
        {
            return;
        }

        MessagePosted?.Invoke(deviceId == null
            ? "输出设备已设为跟随系统默认。"
            : $"输出设备已切换到「{deviceName}」。");
    }

    public Task<IReadOnlyList<AudioOutputService.OutputDeviceInfo>> ListAudioDevicesAsync()
    {
        return _audioOutput.ListDevicesAsync();
    }

    private void OnOutputTargetLost()
    {
        if (_disposed)
        {
            return;
        }

        _outputDeviceId = null;
        Log("audio output target lost: falling back to system default");
        ErrorPosted?.Invoke("所选输出设备已断开，已切回跟随系统默认。");
        _ = SaveSettingsAsync(s => s.AudioOutput.DeviceId.Length == 0
            ? s
            : s with { AudioOutput = new AudioOutputSettings("", "") });
    }

    public async Task ChangeQualityAsync(Quality next)
    {
        if (!await SaveSettingsAsync(nextQuality => nextQuality with { Quality = next }).ConfigureAwait(false))
        {
            return;
        }

        var track = TrackAt(_cursor);
        if (track == null || _activeSource == null)
        {
            MessagePosted?.Invoke($"默认音质已设为{Qualities.LabelOf(next)}。");
            return;
        }

        var currentPosition = SamplePosition();
        var resumeAt = double.IsFinite(currentPosition) && currentPosition > 0.2
            ? currentPosition
            : (_lastKnownPosition > 0.2 ? _lastKnownPosition : (double?)null);
        MessagePosted?.Invoke($"已选择{Qualities.LabelOf(next)}，正在以当前进度重新取流…");
        await PlayAtAsync(_cursor, resumeAt: resumeAt).ConfigureAwait(false);
    }

    public async Task SetVolumeAsync(double value)
    {
        var volume = Math.Clamp(value, 0, 1);
        if (volume > 0)
        {
            _lastAudibleVolume = volume;
        }

        _player.Volume = volume;
        await SaveSettingsAsync(current => current with { Volume = volume }).ConfigureAwait(false);
    }

    public async Task StepVolumeAsync(double delta)
    {
        var current = Math.Round(_settingsController.Current.Volume * 10) / 10;
        await SetVolumeAsync(Math.Clamp(current + delta, 0, 1)).ConfigureAwait(false);
    }

    public async Task ToggleMuteAsync()
    {
        if (_settingsController.Current.Volume > 0)
        {
            _lastAudibleVolume = _settingsController.Current.Volume;
            await SetVolumeAsync(0).ConfigureAwait(false);
            return;
        }

        await SetVolumeAsync(_lastAudibleVolume <= 0 ? 0.85 : _lastAudibleVolume).ConfigureAwait(false);
    }

    public Task CyclePlaybackModeAsync()
    {
        var settings = _settingsController.Current;
        var current = PlaybackModeMath.FromSettings(settings.Shuffle, settings.RepeatMode);
        return SetPlaybackModeAsync(PlaybackModeMath.Next(current));
    }

    public async Task SetPlaybackModeAsync(PlaybackMode mode)
    {
        var settings = _settingsController.Current;
        var current = PlaybackModeMath.FromSettings(settings.Shuffle, settings.RepeatMode);
        if (mode == current)
        {
            return;
        }

        var previousShuffle = settings.Shuffle;
        var (shuffle, repeatMode) = PlaybackModeMath.ToSettings(mode);
        if (!await SaveSettingsAsync(existing => existing with { Shuffle = shuffle, RepeatMode = repeatMode })
                .ConfigureAwait(false))
        {
            return;
        }

        if (shuffle != previousShuffle)
        {
            var active = _cursor >= 0 && _cursor < _order.Count ? _order[_cursor] : 0;
            _order = shuffle
                ? QueueMath.BuildShuffleOrder(_queue.Count, active)
                : IdentityOrder(_queue.Count);
            _cursor = IndexOf(_order, active);
            if (_cursor < 0)
            {
                _cursor = 0;
            }

            _playHistory = Array.Empty<int>();
            _ = SaveQueueAsync();
        }

        MessagePosted?.Invoke($"{PlaybackModeMath.LabelOf(mode)}。");
        Emit();
    }

    public async Task ResetAsync()
    {
        _generation += 1;
        _activeGeneration = -1;
        _activeSource = null;
        _activePlayback = null;
        _sourceFailed = false;
        _pendingSeek = null;
        _resumeTarget = null;
        ClearPendingSeekMute();
        _restoredPosition = null;
        _playHistory = Array.Empty<int>();
        _queue = Array.Empty<Track>();
        _order = Array.Empty<int>();
        _cursor = -1;
        _isPrivateFm = false;
        _lastKnownPosition = 0;
        _lastKnownDuration = 0;
        _listenSeconds = 0;
        _lastListenAt = 0;
        _historyReported = false;
        _consecutiveFailures = 0;
        SetFault(false);
        _player.Pause();
        _player.Source = null;
        DetachActiveFlacStream();
        ResetSeekDrift();
        try
        {
            await QueueStore.ClearAsync(_dataDirectory).ConfigureAwait(false);
        }
        catch
        {
        }

        Emit(false, false);
    }

    public async Task FlushAsync()
    {
        CancelPendingSave();
        TrackSystemVolume();
        await SaveQueueAsync().ConfigureAwait(false);
        await SaveSystemVolumeAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSave();
        try
        {
            _player.PlaybackSession.SeekCompleted -= OnSeekCompleted;
        }
        catch
        {
        }

        DetachActiveFlacStream();
        _coverHttp.Dispose();
        _streamHttp.Dispose();
        _audioOutput.Dispose();
        _player.Dispose();
    }

    private async Task PlayAtAsync(
        int nextCursor,
        int retryCount = 0,
        bool fromHistory = false,
        double? resumeAt = null,
        string? skipNote = null,
        Quality? qualityOverride = null)
    {
        var track = TrackAt(nextCursor);
        if (track == null)
        {
            Log($"play skipped: no track cursor={nextCursor} order={_order.Count} queue={_queue.Count}");
            MessagePosted?.Invoke("该歌曲已不在播放队列中。");
            return;
        }

        if (_disposed)
        {
            return;
        }

        if (!fromHistory && retryCount == 0 && qualityOverride == null)
        {
            var previous = _cursor;
            if (previous >= 0 && previous != nextCursor && previous < _order.Count)
            {
                _playHistory = QueueMath.PushPlayHistory(_playHistory, previous);
            }
        }

        _pendingSeek = resumeAt;
        _resumeTarget = resumeAt;
        ClearPendingSeekMute();
        _listenSeconds = 0;
        _lastListenAt = resumeAt ?? 0;
        _historyReported = false;
        var generation = ++_generation;
        _activeGeneration = generation;
        _activeSource = null;
        _sourceFailed = false;
        _mediaRetryCount = retryCount;
        _usedInitialSeek = false;
        _qualityOverride = qualityOverride;
        _activePlayback = null;
        _startMessagePending = false;
        _lastKnownPosition = resumeAt ?? 0;
        _lastKnownDuration = 0;
        _player.Pause();
        _player.Source = null;
        DetachActiveFlacStream();
        ResetSeekDrift();
        _cursor = nextCursor;
        Emit(false, true);
        var available = (track.Qualities ?? Array.Empty<TrackQualityInfo>())
            .Select(info => info.Quality)
            .ToList();
        _availableQualities = available;
        _requestedQuality = _settingsController.Current.Quality;
        var baseQuality = available.Count > 0
            ? Qualities.FallbackQuality(_requestedQuality, available) ?? _requestedQuality
            : _requestedQuality;
        _effectiveQuality = qualityOverride ?? baseQuality;
        _substituted = available.Count > 0 && _effectiveQuality != _requestedQuality;
        Log($"play gen={generation} cursor={nextCursor} track={track.Id} title={track.Title} quality={_effectiveQuality} retry={retryCount} resume={(resumeAt is { } r ? r.ToString("0.0") : "-")}");
        MessagePosted?.Invoke(skipNote == null
            ? $"正在获取「{track.Title}」的播放资源…"
            : $"已跳过{skipNote}，正在获取「{track.Title}」的播放资源…");
        _ = SaveQueueAsync();
        var session = _sessionProvider();
        if (session == null)
        {
            Log($"resolve skipped gen={generation}: no session");
            if (generation != _generation)
            {
                return;
            }

            Emit(false, false);
            SetFault(true);
            ErrorPosted?.Invoke("尚未登录，请先登录后再播放。");
            return;
        }

        Playback playback;
        try
        {
            playback = await HuaweiApi.ResolvePlaybackAsync(session, track.Id, _effectiveQuality)
                .ConfigureAwait(false);
        }
        catch (Exception error)
        {
            var detail = FormatResolveError(error);
            Log($"resolve failed gen={generation} track={track.Id} quality={_effectiveQuality} retry={retryCount} error={detail}");
            if (generation != _generation)
            {
                return;
            }

            Emit(false, false);
            if (_expiredFailure?.Invoke(error) is { } expired)
            {
                SetFault(true);
                ErrorPosted?.Invoke(expired.Message);
                return;
            }

            if (ShouldTryLowerQualityOnResolveFailure(error)
                && Qualities.LowerQuality(_effectiveQuality, _availableQualities) is { } lower)
            {
                MessagePosted?.Invoke($"{Qualities.LabelOf(_effectiveQuality)}音质获取失败，正在尝试{Qualities.LabelOf(lower)}…");
                _ = PlayAtAsync(nextCursor, retryCount, fromHistory: true, resumeAt: resumeAt, skipNote: skipNote, qualityOverride: lower);
                return;
            }

            HandleResolveFailure(generation, track.Title, detail);
            return;
        }

        if (generation != _generation || _disposed)
        {
            return;
        }

        var resolvedHost = Uri.TryCreate(playback.Url, UriKind.Absolute, out var resolvedUri) ? resolvedUri.Host : "-";
        Log($"resolved gen={generation} track={track.Id} quality={playback.ActualQuality} type={playback.ContentType ?? "-"} host={resolvedHost} duration={(playback.DurationSeconds is { } d ? d.ToString("0.0") : "-")}");
        var (item, flacStream) = await CreatePlaybackItemAsync(
            playback.Url,
            track,
            playback.ActualQuality ?? _effectiveQuality).ConfigureAwait(false);
        if (generation != _generation || _disposed)
        {
            flacStream?.Dispose();
            item.Source.Dispose();
            return;
        }

        if (flacStream != null)
        {
            flacStream.SeekFrameDetected += OnFlacSeekFrameDetected;
            _activeFlacStream = flacStream;
            Log($"flac seek stream attached gen={generation} track={track.Id} dur={flacStream.StreamInfo.DurationSeconds:0.00}");
        }

        _activePlayback = playback;
        _activeSource = playback.Url;
        _startMessagePending = true;
        if (_pendingSeek is > 0)
        {
            _mutedForPendingSeek = true;
            _player.IsMuted = true;
        }

        _player.Source = item;
        _ = ApplyItemThumbnailAsync(item, track);
        _player.Play();
    }

    private void ClearPendingSeekMute()
    {
        if (!_mutedForPendingSeek)
        {
            return;
        }

        _mutedForPendingSeek = false;
        try
        {
            _player.IsMuted = false;
        }
        catch
        {
        }
    }

    private void TryApplyPendingSeek(MediaPlayer sender)
    {
        if (_pendingSeek is not { } seek)
        {
            ClearPendingSeekMute();
            return;
        }

        var duration = _lastKnownDuration > 0 ? _lastKnownDuration : sender.NaturalDuration.TotalSeconds;
        if (!double.IsFinite(duration) || duration <= 0)
        {
            return;
        }

        _pendingSeek = null;
        _usedInitialSeek = true;
        var target = Math.Min(seek, Math.Max(0, duration - 0.5));
        ArmSeekDriftCalibration(target);
        sender.Position = TimeSpan.FromSeconds(target);
        _lastKnownPosition = target;
        _lastListenAt = target;
        ClearPendingSeekMute();
    }

    private bool IsCurrentSource() => _activeGeneration == _generation && _activeSource != null;

    private void OnMediaOpened(MediaPlayer sender, object args)
    {
        if (!IsCurrentSource())
        {
            return;
        }

        var totalSeconds = sender.NaturalDuration.TotalSeconds;
        var flacDuration = _activeFlacStream?.StreamInfo.DurationSeconds ?? 0;
        var durationSeconds = flacDuration > 0
            ? flacDuration
            : double.IsFinite(totalSeconds) && totalSeconds > 0 ? totalSeconds : 0;
        _lastKnownDuration = durationSeconds;
        Log($"opened track={TrackAt(_cursor)?.Id} duration={durationSeconds:0.0}");
        _consecutiveFailures = 0;
        SetFault(false);
        if (_pendingSeek != null)
        {
            if (sender.CurrentState == MediaPlayerState.Playing)
            {
                TryApplyPendingSeek(sender);
            }
        }
        else
        {
            _lastListenAt = sender.Position.TotalSeconds;
        }

        Emit();
    }

    private void OnMediaEnded(MediaPlayer sender, object args)
    {
        if (!IsCurrentSource())
        {
            return;
        }

        ReportPlayback();
        _activeSource = null;
        _startMessagePending = false;
        DetachActiveFlacStream();
        ResetSeekDrift();
        var step = QueueMath.OnEndedAction(_cursor, _order.Count, _settingsController.Current.RepeatMode);
        Log($"ended cursor={_cursor} order={_order.Count} repeat={_settingsController.Current.RepeatMode} stopped={step.Stopped} next={step.Cursor}");
        if (!step.Stopped)
        {
            Emit(false, false);
            _ = PlayAtAsync(step.Cursor);
            return;
        }

        _lastKnownPosition = 0;
        _lastListenAt = 0;
        Emit(false, false);
        MessagePosted?.Invoke("队列播放完毕。");
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        if (!IsCurrentSource())
        {
            return;
        }

        double position = 0;
        try
        {
            position = ApplyPositionDrift(sender.Position.TotalSeconds);
        }
        catch
        {
        }

        ClearPendingSeekMute();
        var resumeAt = _pendingSeek
            ?? (_usedInitialSeek ? _resumeTarget : null)
            ?? (double.IsFinite(position) && position > 1 ? position : (double?)null);
        var hresult = args.ExtendedErrorCode?.HResult ?? 0;
        var host = Uri.TryCreate(_activeSource, UriKind.Absolute, out var activeUri) ? activeUri.Host : "-";
        Log($"media failed error={args.Error} code={hresult:x8} position={position:0.0} retry={_mediaRetryCount} quality={_effectiveQuality} seek={_usedInitialSeek} host={host} detail={args.ErrorMessage}");
        _activeSource = null;
        _activePlayback = null;
        _startMessagePending = false;
        _lastKnownDuration = 0;
        DetachActiveFlacStream();
        ResetSeekDrift();
        Emit(false, false);
        var cursor = _cursor;
        var lower = Qualities.LowerQuality(_effectiveQuality, _availableQualities);
        if (_mediaRetryCount == 0)
        {
            if ((args.Error == MediaPlayerError.SourceNotSupported || _usedInitialSeek) && lower is { } downgraded)
            {
                MessagePosted?.Invoke($"当前音质断点续播失败（{Qualities.LabelOf(_effectiveQuality)}），正在切换{Qualities.LabelOf(downgraded)}继续播放…");
                _ = PlayAtAsync(cursor, 1, fromHistory: true, resumeAt: resumeAt, qualityOverride: downgraded);
                return;
            }

            MessagePosted?.Invoke("音频资源加载失败，正在从断点重新获取一次…");
            _ = PlayAtAsync(cursor, 1, fromHistory: true, resumeAt: resumeAt, qualityOverride: _qualityOverride);
            return;
        }

        if (_mediaRetryCount == 1 && (_usedInitialSeek || lower != null))
        {
            if (lower is { } downgraded)
            {
                MessagePosted?.Invoke($"正在降级为{Qualities.LabelOf(downgraded)}并从断点继续播放…");
                _ = PlayAtAsync(cursor, 2, fromHistory: true, resumeAt: resumeAt, qualityOverride: downgraded);
                return;
            }

            MessagePosted?.Invoke("断点续播失败，正在从头重试…");
            _ = PlayAtAsync(cursor, 2, fromHistory: true, resumeAt: null, qualityOverride: _effectiveQuality);
            return;
        }

        if (_mediaRetryCount == 2 && _usedInitialSeek)
        {
            MessagePosted?.Invoke("断点续播失败，正在从头重试…");
            _ = PlayAtAsync(cursor, 3, fromHistory: true, resumeAt: null, qualityOverride: _effectiveQuality);
            return;
        }

        _consecutiveFailures += 1;
        var reason = FormatMediaFailure(args);
        if (TryAutoSkip(TrackAt(cursor)?.Title ?? "当前歌曲", reason))
        {
            return;
        }

        SetFault(true);
        ErrorPosted?.Invoke($"音频播放失败（{reason}），请重试或切换音质。");
    }

    private void HandleResolveFailure(int generation, string title, string reason)
    {
        if (generation != _generation || _disposed)
        {
            return;
        }

        _consecutiveFailures += 1;
        if (TryAutoSkip(title, reason))
        {
            return;
        }

        SetFault(true);
        ErrorPosted?.Invoke($"获取播放资源失败（{reason}）。");
    }

    private bool TryAutoSkip(string title, string reason)
    {
        var step = QueueMath.AutoSkipAfterFailure(_cursor, _order.Count, _consecutiveFailures);
        if (step.Stopped)
        {
            Log($"autoskip stopped failures={_consecutiveFailures} cursor={_cursor} order={_order.Count}");
            return false;
        }

        Log($"autoskip failures={_consecutiveFailures} cursor={_cursor} -> {step.Cursor}");
        ErrorPosted?.Invoke($"「{title}」无法播放（{reason}），已自动跳到下一首。");
        _ = PlayAtAsync(step.Cursor);
        return true;
    }

    private static bool ShouldTryLowerQualityOnResolveFailure(Exception error)
    {
        if (error is InvalidOperationException && error.InnerException is HttpRequestException or OperationCanceledException)
        {
            return false;
        }

        return true;
    }

    private static string FormatResolveError(Exception error)
    {
        if (error is ProviderException provider)
        {
            var parts = new List<string>(4);
            if (provider.Status != 200)
            {
                parts.Add($"HTTP {provider.Status}");
            }

            if (!string.IsNullOrEmpty(provider.Code) && provider.Code != "unknown")
            {
                parts.Add($"错误码 {provider.Code}");
            }

            if (provider.SubCode != null)
            {
                parts.Add($"子码 {provider.SubCode}");
            }

            if (!string.IsNullOrEmpty(provider.Description))
            {
                parts.Add(provider.Description);
            }

            return parts.Count > 0 ? string.Join(" · ", parts) : $"服务端拒绝（HTTP {provider.Status}）";
        }

        return error.Message;
    }

    private static string FormatMediaFailure(MediaPlayerFailedEventArgs args)
    {
        var hresult = args.ExtendedErrorCode?.HResult ?? 0;
        var kind = args.Error switch
        {
            MediaPlayerError.NetworkError => "网络中断",
            MediaPlayerError.DecodingError => "解码失败",
            MediaPlayerError.SourceNotSupported => "音频源不支持或链接失效",
            MediaPlayerError.Aborted => "播放被中止",
            _ => args.Error.ToString(),
        };
        return hresult != 0 ? $"{kind} 0x{hresult:x8}" : kind;
    }

    private void SetFault(bool value)
    {
        if (_hasFault == value)
        {
            return;
        }

        _hasFault = value;
        Log($"fault={value}");
        FaultChanged?.Invoke(value);
    }

    private void OnCurrentStateChanged(MediaPlayer sender, object args)
    {
        if (!IsCurrentSource())
        {
            return;
        }

        var state = sender.CurrentState;
        if (state == MediaPlayerState.Playing)
        {
            TryApplyPendingSeek(sender);
            TrackSystemVolume();
            var track = TrackAt(_cursor);
            if (_startMessagePending && track != null)
            {
                _startMessagePending = false;
                var served = _activePlayback?.ActualQuality is { } quality
                    ? Qualities.LabelOf(quality)
                    : "服务端未确认音质";
                var suffix = _substituted
                    ? $"（该歌曲未提供{Qualities.LabelOf(_requestedQuality)}，已用{Qualities.LabelOf(_effectiveQuality)}）"
                    : string.Empty;
                MessagePosted?.Invoke($"已开始 {track.Title} · {served}{suffix}");
            }

            if (track != null)
            {
                PlaybackStarted?.Invoke(track);
            }

            UpdateTransportStatus(true);
            Emit(true, false);
            return;
        }

        if (state == MediaPlayerState.Paused)
        {
            UpdateTransportStatus(false);
            Emit(false, false);
            return;
        }

        if (state == MediaPlayerState.Buffering)
        {
            UpdateTransportStatus(true);
            Emit(false, true);
        }
    }

    private void ReportPlayback()
    {
        if (!_settingsController.Current.SyncHistory || _historyReported)
        {
            return;
        }

        var track = TrackAt(_cursor);
        if (track == null)
        {
            return;
        }

        var duration = _lastKnownDuration > 0 ? _lastKnownDuration : 0;
        var decision = QueueMath.HistoryReportDecision(_listenSeconds, duration > 0 ? duration : null, false);
        if (!decision.Report)
        {
            return;
        }

        _historyReported = true;
        var session = _sessionProvider();
        if (session == null)
        {
            return;
        }

        _ = ReportListenAsync(session, track, decision.Seconds, duration);
    }

    private async Task ReportListenAsync(MusicSession session, Track track, int seconds, double duration)
    {
        try
        {
            await HuaweiApi.CreateRecentPlayAsync(
                session,
                new RecentPlayInput(track.Id, track.Title, seconds, duration > 0 ? Math.Ceiling(duration) : null))
                .ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private void TrackSystemVolume()
    {
        if (_disposed || !WindowsAudioSession.TryRead(out var live, out var sessionId, _outputDeviceId))
        {
            return;
        }

        if (!string.Equals(sessionId, _systemSessionId, StringComparison.Ordinal))
        {
            _systemSessionId = sessionId;
            _systemVolumeApplied = false;
        }

        if (!_systemVolumeApplied)
        {
            if (SystemVolumeMemory.NeedsRestore(_systemVolume, live))
            {
                if (WindowsAudioSession.TryWrite(_systemVolume!.Value, _outputDeviceId))
                {
                    _systemVolumeApplied = true;
                    _systemVolumeHoldUntil = Environment.TickCount64 + 2000;
                }

                return;
            }

            _systemVolumeApplied = true;
        }

        if (Environment.TickCount64 < _systemVolumeHoldUntil)
        {
            return;
        }

        if (!SystemVolumeMemory.Equivalent(live, _systemVolume))
        {
            _systemVolume = live;
            _ = SaveSystemVolumeAsync();
        }
    }

    private async Task SaveSystemVolumeAsync()
    {
        if (_systemVolume is not { } volume)
        {
            return;
        }

        try
        {
            await SystemVolumeStore.SaveAsync(_dataDirectory, volume).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private async Task SaveQueueAsync()
    {
        _lastSaveAt = Environment.TickCount64;
        try
        {
            var index = _cursor >= 0 && _cursor < _order.Count ? _order[_cursor] : 0;
            await QueueStore.SaveAsync(_dataDirectory, new SavedQueue(_queue, index, _lastKnownPosition, _isPrivateFm))
                .ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private void CancelPendingSave()
    {
        CancellationTokenSource? pending;
        lock (_saveGate)
        {
            pending = _saveDelay;
            _saveDelay = null;
        }

        if (pending == null)
        {
            return;
        }

        try
        {
            pending.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            pending.Dispose();
        }
    }

    private void SchedulePositionSave()
    {
        if (_disposed)
        {
            return;
        }

        var delay = Math.Max(0, QueueMath.AutosaveDelay(Environment.TickCount64, _lastSaveAt));
        var cancellation = new CancellationTokenSource();
        CancellationTokenSource? previous;
        lock (_saveGate)
        {
            if (_disposed)
            {
                cancellation.Dispose();
                return;
            }

            previous = _saveDelay;
            _saveDelay = cancellation;
        }

        if (previous != null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                previous.Dispose();
            }
        }

        var token = cancellation.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(delay), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!token.IsCancellationRequested && !_disposed)
            {
                await SaveQueueAsync().ConfigureAwait(false);
            }
        });
    }

    private async Task<bool> SaveSettingsAsync(Func<AppSettings, AppSettings> mutate)
    {
        var saved = await _settingsController.UpdateAsync(mutate).ConfigureAwait(false);
        if (!saved)
        {
            ErrorPosted?.Invoke("设置保存失败，请重试。");
        }

        return saved;
    }

    private async Task<(MediaPlaybackItem Item, FlacHttpRandomAccessStream? FlacStream)> CreatePlaybackItemAsync(
        string url,
        Track track,
        Quality? actualQuality)
    {
        FlacHttpRandomAccessStream? flacStream = null;
        if (actualQuality is Quality.Lossless or Quality.HiRes)
        {
            flacStream = await FlacHttpRandomAccessStream.TryCreateAsync(_streamHttp, url).ConfigureAwait(false);
        }

        var source = flacStream != null
            ? MediaSource.CreateFromStream(flacStream, "audio/flac")
            : MediaSource.CreateFromUri(new Uri(url));
        var item = new MediaPlaybackItem(source);
        var properties = item.GetDisplayProperties();
        properties.Type = MediaPlaybackType.Music;
        properties.MusicProperties.Title = track.Title;
        properties.MusicProperties.Artist = string.Join(" / ", track.Artists.Select(artist => artist.Name));
        properties.MusicProperties.AlbumTitle = track.Album?.Title ?? string.Empty;
        var cached = CachedCoverPath(track.CoverUrl);
        if (cached != null)
        {
            try
            {
                await EnsureSmtcCoverCompatibleAsync(cached).ConfigureAwait(false);
                var file = await StorageFile.GetFileFromPathAsync(cached).AsTask().ConfigureAwait(false);
                properties.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
            }
            catch (Exception error)
            {
                Log($"cover cache read failed track={track.Id} error={error.Message}");
            }
        }

        item.ApplyDisplayProperties(properties);
        return (item, flacStream);
    }

    private double ApplyPositionDrift(double rawSeconds)
    {
        if (!double.IsFinite(rawSeconds))
        {
            return 0;
        }

        double drift;
        lock (_seekDriftGate)
        {
            drift = _positionDriftSeconds;
        }

        var adjusted = rawSeconds + drift;
        return _lastKnownDuration > 0
            ? Math.Clamp(adjusted, 0, _lastKnownDuration)
            : Math.Max(0, adjusted);
    }

    private void ResetSeekDrift()
    {
        lock (_seekDriftGate)
        {
            _seekEpoch += 1;
            _positionDriftSeconds = 0;
            _seekTargetSeconds = 0;
            _seekDetectedFrameSeconds = double.NaN;
            _seekCompletedReportedSeconds = double.NaN;
        }

        _sampledRawPos = double.NaN;
        _lastSampledReturn = double.NaN;
    }

    private void ArmSeekDriftCalibration(double targetSeconds)
    {
        int epoch;
        lock (_seekDriftGate)
        {
            epoch = ++_seekEpoch;
            _seekTargetSeconds = targetSeconds;
            _seekDetectedFrameSeconds = double.NaN;
            _seekCompletedReportedSeconds = double.NaN;
            _positionDriftSeconds = 0;
        }

        _sampledRawPos = double.NaN;
        _lastSampledReturn = double.NaN;
        _activeFlacStream?.ArmSeekDetection(epoch);
    }

    private void OnFlacSeekFrameDetected(int epoch, double actualFrameSeconds)
    {
        double drift;
        double reported;
        double target;
        lock (_seekDriftGate)
        {
            if (epoch != _seekEpoch)
            {
                return;
            }

            _seekDetectedFrameSeconds = actualFrameSeconds;
            target = _seekTargetSeconds;
            reported = double.IsFinite(_seekCompletedReportedSeconds)
                ? _seekCompletedReportedSeconds
                : target;
            drift = actualFrameSeconds - reported;
            _positionDriftSeconds = drift;
        }

        _sampledRawPos = double.NaN;
        _lastSampledReturn = double.NaN;
        var calibrated = ApplyPositionDrift(reported);
        _lastKnownPosition = calibrated;
        _lastListenAt = calibrated;
        Log($"flac seek calibrated target={target:0.00} reported={reported:0.00} actual={actualFrameSeconds:0.00} drift={drift:+0.00;-0.00}");
        Emit();
    }

    private void OnSeekCompleted(MediaPlaybackSession sender, object args)
    {
        if (!IsCurrentSource())
        {
            return;
        }

        double reported;
        try
        {
            reported = sender.Position.TotalSeconds;
        }
        catch
        {
            return;
        }

        if (!double.IsFinite(reported))
        {
            return;
        }

        var updated = false;
        lock (_seekDriftGate)
        {
            _seekCompletedReportedSeconds = reported;
            if (double.IsFinite(_seekDetectedFrameSeconds))
            {
                _positionDriftSeconds = _seekDetectedFrameSeconds - reported;
                updated = true;
            }
        }

        _sampledRawPos = double.NaN;
        _lastSampledReturn = double.NaN;
        if (updated)
        {
            var calibrated = ApplyPositionDrift(reported);
            _lastKnownPosition = calibrated;
            _lastListenAt = calibrated;
            Emit();
        }
    }

    private void DetachActiveFlacStream()
    {
        var previous = _activeFlacStream;
        _activeFlacStream = null;
        if (previous != null)
        {
            previous.SeekFrameDetected -= OnFlacSeekFrameDetected;
        }
    }

    private async Task ApplyItemThumbnailAsync(MediaPlaybackItem item, Track track)
    {
        try
        {
            if (_disposed || track.CoverUrl == null)
            {
                Log($"cover skipped track={track.Id} reason={(track.CoverUrl == null ? "no-cover-url" : "disposed")}");
                return;
            }

            var path = CachedCoverPath(track.CoverUrl) ?? await DownloadCoverAsync(track.CoverUrl).ConfigureAwait(false);
            if (path == null)
            {
                Log($"cover unavailable track={track.Id}");
                return;
            }

            if (_disposed || !ReferenceEquals(TrackAt(_cursor), track))
            {
                Log($"cover stale track={track.Id}");
                return;
            }

            await EnsureSmtcCoverCompatibleAsync(path).ConfigureAwait(false);
            var file = await StorageFile.GetFileFromPathAsync(path).AsTask().ConfigureAwait(false);
            var properties = item.GetDisplayProperties();
            properties.Thumbnail = RandomAccessStreamReference.CreateFromFile(file);
            item.ApplyDisplayProperties(properties);
            Log($"cover applied track={track.Id}");
        }
        catch (Exception error)
        {
            Log($"cover failed track={track.Id} error={error.Message}");
        }
    }

    private string? CachedCoverPath(string? url)
    {
        if (url == null)
        {
            return null;
        }

        var path = CoverPathOf(url);
        return File.Exists(path) ? path : null;
    }

    private string CoverPathOf(string url)
    {
        var directory = Path.Combine(_dataDirectory, "covers");
        Directory.CreateDirectory(directory);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        return Path.Combine(directory, hash[..32] + ".jpg");
    }

    private async Task<string?> DownloadCoverAsync(string url)
    {
        var path = CoverPathOf(url);
        if (File.Exists(path))
        {
            return path;
        }

        using var response = await _coverHttp
            .GetAsync(url, HttpCompletionOption.ResponseHeadersRead)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var declared = response.Content.Headers.ContentLength;
        if (declared is > ThumbnailMaxBytes)
        {
            return null;
        }

        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        if (bytes.Length == 0 || bytes.Length > ThumbnailMaxBytes)
        {
            return null;
        }

        if (IsWebP(bytes))
        {
            var jpeg = TranscodeToJpeg(bytes);
            if (jpeg != null)
            {
                Log($"cover downloaded as webp bytes={bytes.Length}, transcoded to jpeg bytes={jpeg.Length}");
                bytes = jpeg;
            }
            else
            {
                Log($"cover webp transcode failed on download, saving as-is bytes={bytes.Length}");
            }
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
            }
        }

        return path;
    }

    private async Task EnsureSmtcCoverCompatibleAsync(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            if (!IsWebP(bytes))
            {
                return;
            }

            var jpeg = TranscodeToJpeg(bytes);
            if (jpeg == null || jpeg.Length == 0 || jpeg.Length > ThumbnailMaxBytes)
            {
                Log($"cover transcode failed path={Path.GetFileName(path)} bytes={bytes.Length}");
                return;
            }

            var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(tempPath, jpeg).ConfigureAwait(false);
                File.Move(tempPath, path, overwrite: true);
                Log($"cover transcoded to jpeg path={Path.GetFileName(path)} bytes={bytes.Length}->{jpeg.Length}");
            }
            finally
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
        catch (Exception error)
        {
            Log($"cover transcode error path={Path.GetFileName(path)} error={error.Message}");
        }
    }

    private static bool IsWebP(byte[] bytes) =>
        bytes.Length >= 12
        && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
        && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P';

    private static byte[]? TranscodeToJpeg(byte[] bytes)
    {
        try
        {
            BitmapSource frame;
            using (var input = new MemoryStream(bytes, writable: false))
            {
                var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame = decoder.Frames[0];
            }

            using var output = new MemoryStream();
            var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            encoder.Save(output);
            return output.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private void UpdateTransportStatus(bool playing)
    {
        try
        {
            _player.SystemMediaTransportControls.PlaybackStatus = playing
                ? MediaPlaybackStatus.Playing
                : MediaPlaybackStatus.Paused;
        }
        catch
        {
        }
    }

    private void Emit(bool playing, bool buffering)
    {
        _isPlaying = playing;
        _isBuffering = buffering;
        Emit();
    }

    private void Emit()
    {
        SnapshotChanged?.Invoke(Snapshot());
    }

    private void Log(string message)
    {
        AppLog.Write(_dataDirectory, message);
    }

    private Track? TrackAt(int cursor)
    {
        var order = _order;
        var queue = _queue;
        if (cursor < 0 || cursor >= order.Count)
        {
            return null;
        }

        var index = order[cursor];
        return index >= 0 && index < queue.Count ? queue[index] : null;
    }

    private static IReadOnlyList<int> IdentityOrder(int count)
    {
        return Enumerable.Range(0, count).ToList();
    }

    private static int IndexOf(IReadOnlyList<int> order, int value)
    {
        for (var index = 0; index < order.Count; index += 1)
        {
            if (order[index] == value)
            {
                return index;
            }
        }

        return -1;
    }
}
