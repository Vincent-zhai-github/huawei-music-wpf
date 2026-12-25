using System.Net.Http;

namespace HuaweiMusic.Core;

public enum DownloadTaskState
{
    Queued,
    Resolving,
    Downloading,
    Completed,
    Failed,
    Cancelled,
}

public enum DownloadEnqueueResult
{
    Enqueued,
    AlreadyActive,
    AlreadyCompleted,
    Unavailable,
}

public sealed record DownloadBatchResult(
    int Enqueued,
    int AlreadyActive,
    int AlreadyCompleted,
    int Unavailable);

public sealed record DownloadSource(string Url, Quality? ActualQuality, string? ContentType, long? ExpectedBytes);

public sealed record DownloadTask(
    string TrackId,
    string Title,
    string Artist,
    string? AlbumTitle,
    DownloadTaskState State,
    Quality? Quality,
    double Progress,
    long ReceivedBytes,
    long? TotalBytes,
    string? Error,
    string? FilePath,
    long FinishedAt);

public sealed record DownloadRecord(
    string TrackId,
    string Title,
    string Artist,
    Quality? Quality,
    string? FilePath,
    long Bytes,
    long FinishedAt,
    bool Success,
    string? Error);

public sealed class DownloadManager : IDisposable
{
    public delegate Task<DownloadSource> SourceResolver(Track track, CancellationToken cancellationToken);

    public delegate Task<HttpResponseMessage> DownloadFetch(
        HttpRequestMessage request, CancellationToken cancellationToken);

    private const int MaxConcurrency = 2;
    private const long ProgressIntervalTicks = 150 * TimeSpan.TicksPerMillisecond;

    private readonly string _dataDirectory;
    private readonly Func<DownloadSettings> _settingsProvider;
    private readonly SourceResolver _resolver;
    private readonly DownloadFetch _fetch;
    private readonly SemaphoreSlim _gate = new(MaxConcurrency, MaxConcurrency);
    private readonly object _sync = new();
    private readonly List<string> _order = new();
    private readonly Dictionary<string, DownloadTask> _tasks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Track> _tracks = new(StringComparer.Ordinal);
    private readonly List<DownloadRecord> _records = new();
    private CancellationTokenSource? _shutdown = new();
    private bool _disposed;
    private Task _lastPersist = Task.CompletedTask;

    private sealed class Job
    {
        public Job(Track track, CancellationTokenSource cancellation)
        {
            Track = track;
            Cancellation = cancellation;
        }

        public Track Track { get; }

        public CancellationTokenSource Cancellation { get; }

        public long LastProgressAt { get; set; }
    }

    public event Action<IReadOnlyList<DownloadTask>>? Changed;

    public event Action<DownloadTask>? TaskCompleted;

    public event Action<DownloadTask>? TaskFailed;

    public DownloadManager(
        string dataDirectory,
        Func<DownloadSettings> settingsProvider,
        SourceResolver resolver,
        DownloadFetch fetch)
    {
        _dataDirectory = dataDirectory;
        _settingsProvider = settingsProvider;
        _resolver = resolver;
        _fetch = fetch;
        _records.AddRange(DownloadStore.LoadAsync(dataDirectory).GetAwaiter().GetResult());
        foreach (var record in _records)
        {
            if (record.Success && !_tasks.ContainsKey(record.TrackId))
            {
                _tasks[record.TrackId] = new DownloadTask(
                    record.TrackId,
                    record.Title,
                    record.Artist,
                    null,
                    DownloadTaskState.Completed,
                    record.Quality,
                    1,
                    record.Bytes,
                    record.Bytes,
                    null,
                    record.FilePath,
                    record.FinishedAt);
                _order.Add(record.TrackId);
            }
        }
    }

    public IReadOnlyList<DownloadTask> Snapshot()
    {
        lock (_sync)
        {
            var tasks = new List<DownloadTask>(_order.Count);
            foreach (var id in _order)
            {
                if (_tasks.TryGetValue(id, out var task))
                {
                    tasks.Add(task);
                }
            }

            return tasks;
        }
    }

    public DownloadEnqueueResult Enqueue(Track track)
    {
        var starts = new List<(string TrackId, CancellationTokenSource Cancellation)>(1);
        DownloadEnqueueResult result;
        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(DownloadManager));
            }

            result = EnqueueCoreLocked(track, starts);
        }

        NotifyChanged();
        StartJobs(starts);
        return result;
    }

    public DownloadBatchResult EnqueueMany(IReadOnlyList<Track> tracks)
    {
        var starts = new List<(string TrackId, CancellationTokenSource Cancellation)>(tracks.Count);
        var enqueued = 0;
        var alreadyActive = 0;
        var alreadyCompleted = 0;
        var unavailable = 0;
        lock (_sync)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(DownloadManager));
            }

            foreach (var track in tracks)
            {
                switch (EnqueueCoreLocked(track, starts))
                {
                    case DownloadEnqueueResult.Enqueued:
                        enqueued++;
                        break;
                    case DownloadEnqueueResult.AlreadyActive:
                        alreadyActive++;
                        break;
                    case DownloadEnqueueResult.AlreadyCompleted:
                        alreadyCompleted++;
                        break;
                    default:
                        unavailable++;
                        break;
                }
            }
        }

        NotifyChanged();
        StartJobs(starts);
        return new DownloadBatchResult(enqueued, alreadyActive, alreadyCompleted, unavailable);
    }

    private DownloadEnqueueResult EnqueueCoreLocked(
        Track track, List<(string TrackId, CancellationTokenSource Cancellation)> starts)
    {
        if (!track.Available)
        {
            return DownloadEnqueueResult.Unavailable;
        }

        if (_tasks.TryGetValue(track.Id, out var existing))
        {
            if (existing.State is DownloadTaskState.Queued
                or DownloadTaskState.Resolving
                or DownloadTaskState.Downloading)
            {
                return DownloadEnqueueResult.AlreadyActive;
            }

            if (existing.State == DownloadTaskState.Completed)
            {
                return DownloadEnqueueResult.AlreadyCompleted;
            }

            var retryCancellation = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken());
            ReplaceLocked(ResetForRetry(existing));
            _tracks[track.Id] = track;
            _jobs[track.Id] = new Job(track, retryCancellation);
            starts.Add((track.Id, retryCancellation));
            return DownloadEnqueueResult.Enqueued;
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken());
        _tasks[track.Id] = new DownloadTask(
            track.Id,
            track.Title,
            track.Artists.Count > 0 ? track.Artists[0].Name : string.Empty,
            track.Album?.Title,
            DownloadTaskState.Queued,
            null,
            0,
            0,
            null,
            null,
            null,
            0);
        _order.Add(track.Id);
        _tracks[track.Id] = track;
        _jobs[track.Id] = new Job(track, cancellation);
        starts.Add((track.Id, cancellation));
        return DownloadEnqueueResult.Enqueued;
    }

    private void StartJobs(List<(string TrackId, CancellationTokenSource Cancellation)> starts)
    {
        foreach (var (trackId, cancellation) in starts)
        {
            _ = RunJobAsync(trackId, cancellation);
        }
    }

    public void Cancel(string trackId)
    {
        Job? job;
        lock (_sync)
        {
            job = _jobs.GetValueOrDefault(trackId);
        }

        if (job == null)
        {
            return;
        }

        try
        {
            job.Cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Retry(string trackId)
    {
        Track? track = null;
        CancellationTokenSource? cancellation = null;
        lock (_sync)
        {
            if (_disposed || !_tasks.TryGetValue(trackId, out var task))
            {
                return;
            }

            if (task.State is not (DownloadTaskState.Failed or DownloadTaskState.Cancelled))
            {
                return;
            }

            if (!_tracks.TryGetValue(trackId, out var retryTrack))
            {
                return;
            }

            track = retryTrack;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken());
            ReplaceLocked(ResetForRetry(task));
            _jobs[trackId] = new Job(track, cancellation);
        }

        NotifyChanged();
        _ = RunJobAsync(trackId, cancellation);
    }

    public void ClearFinished()
    {
        lock (_sync)
        {
            for (var index = _order.Count - 1; index >= 0; index--)
            {
                if (_tasks.TryGetValue(_order[index], out var task)
                    && task.State is DownloadTaskState.Completed
                        or DownloadTaskState.Failed
                        or DownloadTaskState.Cancelled)
                {
                    _tasks.Remove(_order[index]);
                    _tracks.Remove(_order[index]);
                    _order.RemoveAt(index);
                }
            }

            _records.Clear();
        }

        PersistRecords();
        NotifyChanged();
    }

    public bool RemoveFinished(string trackId, bool deleteFile)
    {
        string? filePath = null;
        lock (_sync)
        {
            if (_disposed || !_tasks.TryGetValue(trackId, out var task))
            {
                return false;
            }

            if (task.State is DownloadTaskState.Queued
                or DownloadTaskState.Resolving
                or DownloadTaskState.Downloading)
            {
                return false;
            }

            _tasks.Remove(trackId);
            _tracks.Remove(trackId);
            _jobs.Remove(trackId);
            _order.Remove(trackId);
            for (var index = _records.Count - 1; index >= 0; index--)
            {
                if (string.Equals(_records[index].TrackId, trackId, StringComparison.Ordinal))
                {
                    _records.RemoveAt(index);
                }
            }

            filePath = task.FilePath;
        }

        PersistRecords();
        NotifyChanged();
        if (deleteFile && filePath != null && IsInsideDownloadDirectory(filePath))
        {
            try
            {
                File.Delete(filePath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }

        return true;
    }

    private bool IsInsideDownloadDirectory(string filePath)
    {
        var settings = _settingsProvider();
        var directory = string.IsNullOrWhiteSpace(settings.Directory)
            ? DownloadSettings.DefaultDirectory()
            : settings.Directory;
        try
        {
            var root = Path.GetFullPath(directory);
            if (!root.EndsWith(Path.DirectorySeparatorChar))
            {
                root += Path.DirectorySeparatorChar;
            }

            var full = Path.GetFullPath(filePath);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is ArgumentException
            or IOException
            or UnauthorizedAccessException
            or System.Security.SecurityException
            or NotSupportedException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? shutdown;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            shutdown = _shutdown;
            _shutdown = null;
        }

        shutdown?.Cancel();
        shutdown?.Dispose();
    }

    private async Task RunJobAsync(string trackId, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        var acquired = false;
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            await RunCoreAsync(trackId, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!acquired)
        {
            MarkCancelled(trackId);
        }
        finally
        {
            if (acquired)
            {
                _gate.Release();
            }

            RemoveJob(trackId, cancellation);
        }
    }

    private async Task RunCoreAsync(string trackId, CancellationToken token)
    {
        string? temporaryPath = null;
        try
        {
            Track track;
            lock (_sync)
            {
                if (!_tasks.TryGetValue(trackId, out _)
                    || !_tracks.TryGetValue(trackId, out var found))
                {
                    return;
                }

                track = found;
            }

            UpdateState(trackId, DownloadTaskState.Resolving);
            var source = await _resolver(track, token).ConfigureAwait(false);
            if (!SafeMediaUrl.IsSafeMediaUrl(source.Url))
            {
                throw new InvalidOperationException("音频地址未通过安全校验");
            }

            var settings = _settingsProvider();
            var directory = string.IsNullOrWhiteSpace(settings.Directory)
                ? DownloadSettings.DefaultDirectory()
                : settings.Directory;
            Directory.CreateDirectory(directory);

            temporaryPath = Path.Combine(directory, $"~{Guid.NewGuid():N}.downloading");
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Url);
            using var response = await _fetch(request, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var declared = response.Content.Headers.ContentLength;
            var total = source.ExpectedBytes ?? declared;
            UpdateProgress(trackId, DownloadTaskState.Downloading, 0, total);

            var received = 0L;
            await using (var output = File.Create(temporaryPath))
            {
                await using var input = await response.Content
                    .ReadAsStreamAsync(token).ConfigureAwait(false);
                var buffer = new byte[96 * 1024];
                while (true)
                {
                    var read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    received += read;
                    ReportProgress(trackId, received, total);
                }
            }

            if (total is long expected && received != expected)
            {
                throw new InvalidDataException($"文件大小与声明不符（应为 {expected} 字节，实际 {received} 字节）");
            }

            var fileName = DownloadPathPolicy.BuildFileName(
                track.Title, track.Artists, FormatFor(track, source.ActualQuality), source.ContentType);
            var target = DownloadPathPolicy.ResolveTargetPath(directory, fileName);
            File.Move(temporaryPath, target, overwrite: false);
            temporaryPath = null;
            Complete(trackId, target, received, source.ActualQuality);
        }
        catch (OperationCanceledException)
        {
            Cleanup(temporaryPath);
            MarkCancelled(trackId);
        }
        catch (Exception error)
        {
            Cleanup(temporaryPath);
            Fail(trackId, error.Message);
        }
    }

    private void ReportProgress(string trackId, long received, long? total)
    {
        lock (_sync)
        {
            if (!_tasks.TryGetValue(trackId, out var task) || task.State != DownloadTaskState.Downloading)
            {
                return;
            }

            var now = DateTime.UtcNow.Ticks;
            var job = _jobs.GetValueOrDefault(trackId);
            if (job != null && now - job.LastProgressAt < ProgressIntervalTicks && received < (total ?? long.MaxValue))
            {
                return;
            }

            if (job != null)
            {
                job.LastProgressAt = now;
            }

            _tasks[trackId] = task with
            {
                ReceivedBytes = received,
                TotalBytes = total,
                Progress = total is long size && size > 0 ? Math.Min(1, received / (double)size) : 0,
            };
        }

        NotifyChanged();
    }

    private void UpdateState(string trackId, DownloadTaskState state)
    {
        lock (_sync)
        {
            if (!_tasks.TryGetValue(trackId, out var task))
            {
                return;
            }

            _tasks[trackId] = task with
            {
                State = state,
                Error = null,
                Progress = state is DownloadTaskState.Completed ? 1 : 0,
                ReceivedBytes = state is DownloadTaskState.Completed ? task.ReceivedBytes : 0,
            };
        }

        NotifyChanged();
    }

    private void UpdateProgress(string trackId, DownloadTaskState state, long received, long? total)
    {
        lock (_sync)
        {
            if (!_tasks.TryGetValue(trackId, out var task))
            {
                return;
            }

            _tasks[trackId] = task with
            {
                State = state,
                ReceivedBytes = received,
                TotalBytes = total,
                Progress = 0,
                Error = null,
            };
        }

        NotifyChanged();
    }

    private void Complete(string trackId, string filePath, long bytes, Quality? quality)
    {
        DownloadTask task;
        lock (_sync)
        {
            if (!_tasks.TryGetValue(trackId, out var current))
            {
                return;
            }

            task = current with
            {
                State = DownloadTaskState.Completed,
                Quality = quality,
                Progress = 1,
                ReceivedBytes = bytes,
                TotalBytes = bytes,
                Error = null,
                FilePath = filePath,
                FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            _tasks[trackId] = task;
            _records.Add(new DownloadRecord(
                task.TrackId, task.Title, task.Artist, quality, filePath, bytes,
                task.FinishedAt, true, null));
        }

        PersistRecords();
        NotifyChanged();
        TaskCompleted?.Invoke(task);
    }

    private void Fail(string trackId, string error)
    {
        DownloadTask task;
        lock (_sync)
        {
            if (!_tasks.TryGetValue(trackId, out var current))
            {
                return;
            }

            task = current with
            {
                State = DownloadTaskState.Failed,
                Error = error.Length > 300 ? error[..300] : error,
                FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
            _tasks[trackId] = task;
            _records.Add(new DownloadRecord(
                task.TrackId, task.Title, task.Artist, null, null,
                task.ReceivedBytes, task.FinishedAt, false, task.Error));
        }

        PersistRecords();
        NotifyChanged();
        TaskFailed?.Invoke(task);
    }

    private void MarkCancelled(string trackId)
    {
        lock (_sync)
        {
            if (!_tasks.TryGetValue(trackId, out var task))
            {
                return;
            }

            if (task.State is DownloadTaskState.Completed)
            {
                return;
            }

            _tasks[trackId] = task with
            {
                State = DownloadTaskState.Cancelled,
                FinishedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };
        }

        NotifyChanged();
    }

    private void RemoveJob(string trackId, CancellationTokenSource cancellation)
    {
        lock (_sync)
        {
            if (_jobs.TryGetValue(trackId, out var job)
                && ReferenceEquals(job.Cancellation, cancellation))
            {
                _jobs.Remove(trackId);
            }
        }

        cancellation.Dispose();
    }

    private void ReplaceLocked(DownloadTask task)
    {
        _tasks[task.TrackId] = task;
    }

    private DownloadTask ResetForRetry(DownloadTask task)
    {
        return task with
        {
            State = DownloadTaskState.Queued,
            Quality = null,
            Progress = 0,
            ReceivedBytes = 0,
            TotalBytes = null,
            Error = null,
            FilePath = null,
            FinishedAt = 0,
        };
    }

    private CancellationToken ShutdownToken()
    {
        return _shutdown?.Token ?? new CancellationToken(true);
    }

    private static string? FormatFor(Track track, Quality? quality)
    {
        if (quality == null)
        {
            return track.Qualities is { Count: > 0 } qualities ? qualities[^1].Format : null;
        }

        return track.Qualities?.FirstOrDefault(info => info.Quality == quality)?.Format;
    }

    private void Cleanup(string? temporaryPath)
    {
        if (temporaryPath == null)
        {
            return;
        }

        try
        {
            File.Delete(temporaryPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void NotifyChanged()
    {
        var snapshot = Snapshot();
        Changed?.Invoke(snapshot);
    }

    private void PersistRecords()
    {
        List<DownloadRecord> records;
        lock (_sync)
        {
            records = new List<DownloadRecord>(_records);
        }

        _lastPersist = DownloadStore.SaveAsync(_dataDirectory, records);
    }

    public Task LastPersist => _lastPersist;
}