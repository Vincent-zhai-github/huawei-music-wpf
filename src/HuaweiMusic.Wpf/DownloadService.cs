using System.Net.Http;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public sealed class DownloadService : IDisposable
{
    private readonly Func<MusicSession?> _sessionProvider;
    private readonly AppSettingsController _settingsController;
    private readonly HttpClient _http;
    private readonly DownloadManager _manager;

    public event Action<IReadOnlyList<DownloadTask>>? Changed;

    public event Action<DownloadTask>? TaskCompleted;

    public event Action<DownloadTask>? TaskFailed;

    public DownloadService(
        Func<MusicSession?> sessionProvider, AppSettingsController settingsController, string dataDirectory)
    {
        _sessionProvider = sessionProvider;
        _settingsController = settingsController;
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        _manager = new DownloadManager(
            dataDirectory,
            () => _settingsController.Current.Download,
            ResolveSourceAsync,
            SendAsync);
        _manager.Changed += tasks => Changed?.Invoke(tasks);
        _manager.TaskCompleted += task => TaskCompleted?.Invoke(task);
        _manager.TaskFailed += task => TaskFailed?.Invoke(task);
    }

    public DownloadManager Manager => _manager;

    public IReadOnlyList<DownloadTask> Snapshot() => _manager.Snapshot();

    public DownloadEnqueueResult Enqueue(Track track) => _manager.Enqueue(track);

    public DownloadBatchResult EnqueueMany(IReadOnlyList<Track> tracks) => _manager.EnqueueMany(tracks);

    public bool RemoveFinished(string trackId, bool deleteFile) => _manager.RemoveFinished(trackId, deleteFile);

    public void Cancel(string trackId) => _manager.Cancel(trackId);

    public void Retry(string trackId) => _manager.Retry(trackId);

    public void ClearFinished() => _manager.ClearFinished();

    public void Dispose()
    {
        _manager.Dispose();
        _http.Dispose();
    }

    private async Task<DownloadSource> ResolveSourceAsync(Track track, CancellationToken cancellationToken)
    {
        var session = _sessionProvider();
        if (session == null)
        {
            throw new InvalidOperationException("请先登录后再下载");
        }

        var settings = _settingsController.Current.Download;
        var requested = settings.Quality ?? _settingsController.Current.Quality;
        var available = track.Qualities is { Count: > 0 } qualities
            ? qualities.Select(info => info.Quality).ToList()
            : null;
        var effective = available is { Count: > 0 }
            ? Qualities.FallbackQuality(requested, available) ?? requested
            : requested;
        if (effective == Quality.Ultra)
        {
            effective = Quality.Lossless;
        }

        var playback = await HuaweiApi.ResolvePlaybackAsync(
            session, track.Id, effective, cancellationToken: cancellationToken).ConfigureAwait(false);
        var actual = playback.ActualQuality ?? effective;
        var size = track.Qualities?.FirstOrDefault(info => info.Quality == actual)?.FileSize;
        long? expectedBytes = size is > 0 and < long.MaxValue ? (long?)size : null;
        return new DownloadSource(playback.Url, actual, playback.ContentType, expectedBytes);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        return await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
    }
}
