using System.Net;
using System.Net.Http;

namespace HuaweiMusic.Core.Tests;

public sealed class DownloadManagerTests : IDisposable
{
    private readonly string _dataDirectory = TestPaths.CreateTempDirectory("download-store");

    private readonly string _targetDirectory = TestPaths.CreateTempDirectory("download-target");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dataDirectory, true);
            Directory.Delete(_targetDirectory, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static Track T(
        string id,
        bool available = true,
        IReadOnlyList<TrackQualityInfo>? qualities = null) => new()
    {
        Id = id,
        Title = $"标题{id}",
        Artists = [new ArtistRef("a1", "艺人甲")],
        Available = available,
        Qualities = qualities,
    };

    private DownloadManager CreateManager(
        DownloadManager.SourceResolver? resolver = null,
        DownloadManager.DownloadFetch? fetch = null,
        DownloadSettings? settings = null)
    {
        return new DownloadManager(
            _dataDirectory,
            () => settings ?? new DownloadSettings(_targetDirectory, Quality.Lossless),
            resolver ?? DefaultResolver,
            fetch ?? DefaultFetch);
    }

    private static Task<DownloadSource> DefaultResolver(Track track, CancellationToken token)
    {
        return Task.FromResult(
            new DownloadSource($"https://audio.dbankcdn.cn/{track.Id}.mp3", Quality.Lossless, "audio/mpeg", null));
    }

    private static Task<HttpResponseMessage> DefaultFetch(HttpRequestMessage request, CancellationToken token)
    {
        var content = new byte[] { 1, 2, 3, 4, 5 };
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(content)),
        });
    }

    private static async Task<DownloadTask> AwaitState(
        DownloadManager manager, string trackId, DownloadTaskState state)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            var task = manager.Snapshot().FirstOrDefault(item => item.TrackId == trackId);
            if (task != null && task.State == state)
            {
                return task;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException($"任务 {trackId} 未在预期时间内进入 {state}");
    }

    private static async Task AwaitCondition(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(20);
        }

        throw new TimeoutException("条件未在预期时间内满足");
    }

    [Fact]
    public async Task SuccessfulDownloadWritesAtomicallyNamedFile()
    {
        var manager = CreateManager();
        Assert.Equal(DownloadEnqueueResult.Enqueued, manager.Enqueue(T("a")));

        var task = await AwaitState(manager, "a", DownloadTaskState.Completed);
        Assert.Equal("艺人甲 - 标题a.mp3", Path.GetFileName(task.FilePath));
        Assert.True(File.Exists(task.FilePath));
        Assert.Equal(5, task.ReceivedBytes);
        Assert.Equal(Quality.Lossless, task.Quality);
        Assert.Null(task.Error);
        Assert.True(task.FinishedAt > 0);
        await manager.LastPersist;
        Assert.Empty(Directory.GetFiles(_targetDirectory, "*.downloading"));
    }

    [Fact]
    public async Task FileSizeMismatchFailsAndCleansTempFile()
    {
        var manager = CreateManager(
            resolver: (track, token) => Task.FromResult(
                new DownloadSource(
                    $"https://audio.dbankcdn.cn/{track.Id}.mp3", Quality.Lossless, "audio/mpeg", 100)));
        manager.Enqueue(T("a"));

        var task = await AwaitState(manager, "a", DownloadTaskState.Failed);
        Assert.Contains("大小与声明不符", task.Error);
        Assert.False(File.Exists(task.FilePath));
        await manager.LastPersist;
        Assert.Empty(Directory.GetFiles(_targetDirectory, "*.downloading"));
    }

    [Fact]
    public async Task HttpErrorMarksTaskFailed()
    {
        var manager = CreateManager(
            fetch: (request, token) => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("no") }));
        manager.Enqueue(T("a"));

        var task = await AwaitState(manager, "a", DownloadTaskState.Failed);
        Assert.NotNull(task.Error);
        Assert.False(File.Exists(task.FilePath));
        await manager.LastPersist;
    }

    [Fact]
    public async Task ResolverFailureMarksTaskFailedWithReason()
    {
        var manager = CreateManager(
            resolver: (track, token) => throw new InvalidOperationException("请先登录后再下载"));
        manager.Enqueue(T("a"));

        var task = await AwaitState(manager, "a", DownloadTaskState.Failed);
        Assert.Equal("请先登录后再下载", task.Error);
        await manager.LastPersist;
    }

    [Fact]
    public async Task UnsafeUrlIsRejected()
    {
        var manager = CreateManager(
            resolver: (track, token) => Task.FromResult(
                new DownloadSource("http://evil.example.com/x.mp3", Quality.Standard, null, null)));
        manager.Enqueue(T("a"));

        var task = await AwaitState(manager, "a", DownloadTaskState.Failed);
        Assert.Contains("安全校验", task.Error);
        await manager.LastPersist;
    }

    [Fact]
    public async Task CancelDuringDownloadMarksCancelledAndCleansTempFile()
    {
        var blocked = new SemaphoreSlim(0, 1);
        var manager = CreateManager(fetch: (request, token) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new BlockingStream(blocked)),
            }));
        manager.Enqueue(T("a"));
        await AwaitState(manager, "a", DownloadTaskState.Downloading);

        manager.Cancel("a");
        await AwaitState(manager, "a", DownloadTaskState.Cancelled);
        Assert.Empty(Directory.GetFiles(_targetDirectory, "*.downloading"));
    }

    [Fact]
    public async Task ActiveTaskRejectsDuplicateEnqueueButFinishedTasksRequeue()
    {
        var gate = new TaskCompletionSource();
        var manager = CreateManager(resolver: async (track, token) =>
        {
            await gate.Task.WaitAsync(token);
            return await DefaultResolver(track, token);
        });

        Assert.Equal(DownloadEnqueueResult.Enqueued, manager.Enqueue(T("a")));
        await AwaitState(manager, "a", DownloadTaskState.Resolving);
        Assert.Equal(DownloadEnqueueResult.AlreadyActive, manager.Enqueue(T("a")));

        gate.SetResult();
        await AwaitState(manager, "a", DownloadTaskState.Completed);
        Assert.Equal(DownloadEnqueueResult.AlreadyCompleted, manager.Enqueue(T("a")));

        manager.ClearFinished();
        Assert.Equal(DownloadEnqueueResult.Enqueued, manager.Enqueue(T("a")));
        await AwaitState(manager, "a", DownloadTaskState.Completed);
        await manager.LastPersist;
    }

    [Fact]
    public void UnavailableTrackIsRejected()
    {
        var manager = CreateManager();
        Assert.Equal(DownloadEnqueueResult.Unavailable, manager.Enqueue(T("gone", available: false)));
        Assert.Empty(manager.Snapshot());
    }

    [Fact]
    public async Task ConcurrencyNeverExceedsTwo()
    {
        var gate = new TaskCompletionSource();
        var active = 0;
        var maxActive = 0;
        var sync = new object();
        var manager = CreateManager(fetch: async (request, token) =>
        {
            var now = Interlocked.Increment(ref active);
            lock (sync)
            {
                maxActive = Math.Max(maxActive, now);
            }

            await gate.Task.WaitAsync(token);
            Interlocked.Decrement(ref active);
            return await DefaultFetch(request, token);
        });

        manager.Enqueue(T("a"));
        manager.Enqueue(T("b"));
        manager.Enqueue(T("c"));

        await AwaitCondition(() => Volatile.Read(ref active) == 2);
        Assert.Equal(DownloadTaskState.Queued, manager.Snapshot().Single(t => t.TrackId == "c").State);

        gate.SetResult();
        await AwaitState(manager, "a", DownloadTaskState.Completed);
        await AwaitState(manager, "b", DownloadTaskState.Completed);
        await AwaitState(manager, "c", DownloadTaskState.Completed);
        await manager.LastPersist;
        Assert.True(maxActive <= 2);
    }

    [Fact]
    public async Task FailedTaskCanBeRetriedAndCompletes()
    {
        var failing = true;
        var manager = CreateManager(fetch: (request, token) =>
        {
            if (failing)
            {
                return Task.FromResult(
                    new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("x") });
            }

            return DefaultFetch(request, token);
        });

        manager.Enqueue(T("a"));
        await AwaitState(manager, "a", DownloadTaskState.Failed);

        failing = false;
        manager.Retry("a");
        var task = await AwaitState(manager, "a", DownloadTaskState.Completed);
        Assert.True(File.Exists(task.FilePath));
        await manager.LastPersist;
    }

    [Fact]
    public async Task ClearFinishedRemovesFinishedAndKeepsActive()
    {
        var gate = new TaskCompletionSource();
        var manager = CreateManager(resolver: async (track, token) =>
        {
            await gate.Task.WaitAsync(token);
            return await DefaultResolver(track, token);
        });

        manager.Enqueue(T("a"));
        manager.Enqueue(T("b"));
        await AwaitState(manager, "a", DownloadTaskState.Resolving);

        manager.Cancel("a");
        await AwaitState(manager, "a", DownloadTaskState.Cancelled);

        gate.SetResult();
        await AwaitState(manager, "b", DownloadTaskState.Completed);

        manager.ClearFinished();
        await manager.LastPersist;
        Assert.Empty(manager.Snapshot());
    }

    [Fact]
    public async Task PersistedHistoryIsReloadedByNewManager()
    {
        var first = CreateManager();
        first.Enqueue(T("a"));
        await AwaitState(first, "a", DownloadTaskState.Completed);
        await AwaitCondition(() => File.Exists(Path.Combine(_dataDirectory, "downloads.json")));

        var second = CreateManager();
        var task = second.Snapshot().Single(item => item.TrackId == "a");
        Assert.Equal(DownloadTaskState.Completed, task.State);
        Assert.Equal(first.Snapshot().Single(item => item.TrackId == "a").FilePath, task.FilePath);
    }

    [Fact]
    public async Task EnqueueManyCountsMixedResultsAndStartsNewJobs()
    {
        var gate = new TaskCompletionSource();
        var manager = CreateManager(resolver: async (track, token) =>
        {
            if (track.Id == "held")
            {
                await gate.Task.WaitAsync(token);
            }

            return await DefaultResolver(track, token);
        });

        manager.Enqueue(T("first"));
        await AwaitState(manager, "first", DownloadTaskState.Completed);
        manager.Enqueue(T("held"));
        await AwaitState(manager, "held", DownloadTaskState.Resolving);

        var batch = manager.EnqueueMany([
            T("held"),
            T("first"),
            T("new1"),
            T("new2"),
            T("gone", available: false),
        ]);
        Assert.Equal(2, batch.Enqueued);
        Assert.Equal(1, batch.AlreadyActive);
        Assert.Equal(1, batch.AlreadyCompleted);
        Assert.Equal(1, batch.Unavailable);
        Assert.Equal(4, manager.Snapshot().Count);
        await AwaitState(manager, "new1", DownloadTaskState.Completed);
        await AwaitState(manager, "new2", DownloadTaskState.Completed);
        Assert.Equal(
            DownloadTaskState.Resolving,
            manager.Snapshot().Single(item => item.TrackId == "held").State);
        gate.SetResult();
        await AwaitState(manager, "held", DownloadTaskState.Completed);
        await manager.LastPersist;
    }

    [Fact]
    public async Task EnqueueManyRunsAllThroughConcurrencyGate()
    {
        var gate = new TaskCompletionSource();
        var active = 0;
        var manager = CreateManager(fetch: async (request, token) =>
        {
            Interlocked.Increment(ref active);
            try
            {
                await gate.Task.WaitAsync(token);
                return await DefaultFetch(request, token);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        var batch = manager.EnqueueMany([T("a"), T("b"), T("c"), T("d")]);
        Assert.Equal(4, batch.Enqueued);
        await AwaitCondition(() => Volatile.Read(ref active) == 2);
        gate.SetResult();
        await AwaitState(manager, "a", DownloadTaskState.Completed);
        await AwaitState(manager, "b", DownloadTaskState.Completed);
        await AwaitState(manager, "c", DownloadTaskState.Completed);
        await AwaitState(manager, "d", DownloadTaskState.Completed);
        await manager.LastPersist;
    }

    [Fact]
    public async Task RemoveFinishedDeletesRecordAndFile()
    {
        var manager = CreateManager();
        manager.Enqueue(T("a"));
        var task = await AwaitState(manager, "a", DownloadTaskState.Completed);
        await manager.LastPersist;
        Assert.True(File.Exists(Path.Combine(_dataDirectory, "downloads.json")));

        Assert.True(manager.RemoveFinished("a", deleteFile: true));
        await manager.LastPersist;
        Assert.Empty(manager.Snapshot());
        Assert.False(File.Exists(task.FilePath));
        var content = File.ReadAllText(Path.Combine(_dataDirectory, "downloads.json"));
        Assert.DoesNotContain("\"trackId\":\"a\"", content, StringComparison.Ordinal);

        var reloaded = CreateManager();
        Assert.Empty(reloaded.Snapshot());
    }

    [Fact]
    public async Task RemoveFinishedKeepsFileOutsideDownloadDirectory()
    {
        var currentDirectory = _targetDirectory;
        var manager = new DownloadManager(
            _dataDirectory,
            () => new DownloadSettings(currentDirectory, Quality.Lossless),
            DefaultResolver,
            DefaultFetch);
        manager.Enqueue(T("a"));
        var task = await AwaitState(manager, "a", DownloadTaskState.Completed);
        Assert.True(File.Exists(task.FilePath));

        currentDirectory = _dataDirectory;
        Assert.True(manager.RemoveFinished("a", deleteFile: true));
        await manager.LastPersist;
        Assert.True(File.Exists(task.FilePath));
    }

    [Fact]
    public async Task RemoveFinishedRejectsActiveTaskAndKeepsFileUnlessAsked()
    {
        var gate = new TaskCompletionSource();
        var manager = CreateManager(resolver: async (track, token) =>
        {
            await gate.Task.WaitAsync(token);
            return await DefaultResolver(track, token);
        });

        manager.Enqueue(T("a"));
        await AwaitState(manager, "a", DownloadTaskState.Resolving);
        Assert.False(manager.RemoveFinished("a", deleteFile: true));
        Assert.Single(manager.Snapshot());

        gate.SetResult();
        var task = await AwaitState(manager, "a", DownloadTaskState.Completed);
        Assert.True(manager.RemoveFinished("a", deleteFile: false));
        await manager.LastPersist;
        Assert.Empty(manager.Snapshot());
        Assert.True(File.Exists(task.FilePath));
    }

    [Fact]
    public async Task CancelQueuedTaskReleasesJobAndAllowsRetry()
    {
        var gate = new TaskCompletionSource();
        var active = 0;
        var manager = CreateManager(fetch: async (request, token) =>
        {
            Interlocked.Increment(ref active);
            try
            {
                await gate.Task.WaitAsync(token);
                return await DefaultFetch(request, token);
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        });

        manager.Enqueue(T("a"));
        manager.Enqueue(T("b"));
        manager.Enqueue(T("c"));
        await AwaitCondition(() => Volatile.Read(ref active) == 2);

        manager.Cancel("c");
        var cancelled = await AwaitState(manager, "c", DownloadTaskState.Cancelled);
        Assert.Equal(DownloadTaskState.Cancelled, cancelled.State);

        gate.SetResult();
        await AwaitState(manager, "a", DownloadTaskState.Completed);
        await AwaitState(manager, "b", DownloadTaskState.Completed);

        manager.Retry("c");
        var retried = await AwaitState(manager, "c", DownloadTaskState.Completed);
        Assert.True(File.Exists(retried.FilePath));
        await manager.LastPersist;
    }

    private sealed class BlockingStream : Stream
    {
        private readonly SemaphoreSlim _gate;

        public BlockingStream(SemaphoreSlim gate)
        {
            _gate = gate;
        }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            return 0;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
