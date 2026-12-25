using System.Diagnostics;
using System.IO;
using System.Net.Http;
using HuaweiMusic.Core;
using Velopack;
using Velopack.Sources;

namespace HuaweiMusic.Wpf;

public enum UpdateStatus
{
    Idle,
    NotInstalled,
    Checking,
    UpToDate,
    Available,
    Downloading,
    ReadyToRestart,
    Error,
}

public sealed record UpdateSnapshot(
    UpdateStatus Status,
    string CurrentVersion,
    string? AvailableVersion,
    string Message,
    int ProgressPercent,
    string? SourceLabel,
    bool IsInstalled);

public sealed class UpdateService
{
    private readonly AppSettingsController _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private UpdateManager? _activeManager;
    private UpdateInfo? _pendingUpdate;
    private string? _activeSourceLabel;

    public UpdateService(AppSettingsController settings)
    {
        _settings = settings;
        CurrentVersion = ResolveCurrentVersion();
        State = new UpdateSnapshot(
            UpdateStatus.Idle,
            CurrentVersion,
            null,
            "点击检查是否有可用更新。",
            0,
            null,
            IsVelopackInstalled());
    }

    public string CurrentVersion { get; }

    public UpdateSnapshot State { get; private set; }

    public event Action<UpdateSnapshot>? StateChanged;

    public async Task<UpdateSnapshot> CheckForUpdatesAsync(bool silent = false)
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            return State;
        }

        try
        {
            var targets = UpdateFeedPlanner.BuildTargets(_settings.Current.Update.CustomFeedUrl);
            var installed = IsVelopackInstalled();
            if (!installed)
            {
                if (silent)
                {
                    return State;
                }

                return Publish(new UpdateSnapshot(
                    UpdateStatus.NotInstalled,
                    CurrentVersion,
                    null,
                    "当前为开发或未通过自动更新包安装的模式，请从发布页下载新版安装包。",
                    0,
                    null,
                    false));
            }

            Publish(new UpdateSnapshot(
                UpdateStatus.Checking,
                CurrentVersion,
                null,
                "正在检查更新…",
                0,
                null,
                true));

            Exception? lastError = null;
            foreach (var target in targets)
            {
                try
                {
                    var manager = CreateManager(target);
                    var info = await manager.CheckForUpdatesAsync().ConfigureAwait(false);
                    if (info == null)
                    {
                        _activeManager = null;
                        _pendingUpdate = null;
                        _activeSourceLabel = target.Label;
                        return Publish(new UpdateSnapshot(
                            UpdateStatus.UpToDate,
                            CurrentVersion,
                            null,
                            $"已是最新版本（v{CurrentVersion}）。",
                            0,
                            target.Label,
                            true));
                    }

                    _activeManager = manager;
                    _pendingUpdate = info;
                    _activeSourceLabel = target.Label;
                    var version = info.TargetFullRelease.Version.ToString();
                    return Publish(new UpdateSnapshot(
                        UpdateStatus.Available,
                        CurrentVersion,
                        version,
                        $"发现新版本 v{version}（来源：{target.Label}）。",
                        0,
                        target.Label,
                        true));
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    AppLog.Write("update", $"Check failed from {target.Label} ({target.Location}): {ex.Message}");
                }
            }

            var errorText = FormatError(lastError);
            return Publish(new UpdateSnapshot(
                UpdateStatus.Error,
                CurrentVersion,
                null,
                errorText,
                0,
                null,
                true));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UpdateSnapshot> DownloadUpdateAsync()
    {
        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
        {
            return State;
        }

        try
        {
            var manager = _activeManager;
            var pending = _pendingUpdate;
            if (manager == null || pending == null)
            {
                return Publish(State with
                {
                    Status = UpdateStatus.Error,
                    Message = "没有可下载的更新，请重新检查更新。",
                });
            }

            var targetVersion = pending.TargetFullRelease.Version.ToString();
            Publish(new UpdateSnapshot(
                UpdateStatus.Downloading,
                CurrentVersion,
                targetVersion,
                $"正在下载 v{targetVersion}… 0%",
                0,
                _activeSourceLabel,
                true));

            var lastReported = -1;
            await manager.DownloadUpdatesAsync(pending, progress =>
            {
                var clamped = Math.Clamp(progress, 0, 100);
                if (clamped == lastReported)
                {
                    return;
                }

                lastReported = clamped;
                Publish(new UpdateSnapshot(
                    UpdateStatus.Downloading,
                    CurrentVersion,
                    targetVersion,
                    $"正在下载 v{targetVersion}… {clamped}%",
                    clamped,
                    _activeSourceLabel,
                    true));
            }).ConfigureAwait(false);

            return Publish(new UpdateSnapshot(
                UpdateStatus.ReadyToRestart,
                CurrentVersion,
                targetVersion,
                $"v{targetVersion} 已下载完成，重启应用后生效。",
                100,
                _activeSourceLabel,
                true));
        }
        catch (Exception ex)
        {
            AppLog.Write("update", $"Download failed: {ex.Message}");
            return Publish(new UpdateSnapshot(
                UpdateStatus.Error,
                CurrentVersion,
                _pendingUpdate?.TargetFullRelease.Version.ToString(),
                FormatError(ex),
                0,
                _activeSourceLabel,
                true));
        }
        finally
        {
            _gate.Release();
        }
    }

    public bool ApplyAndRestart(Action? beforeRestart = null)
    {
        var manager = _activeManager;
        var pending = _pendingUpdate;
        if (manager == null || pending == null)
        {
            return false;
        }

        try
        {
            beforeRestart?.Invoke();
            SingleInstance.Release();
            manager.ApplyUpdatesAndRestart(pending);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Write("update", $"ApplyUpdatesAndRestart failed: {ex.Message}");
            Publish(new UpdateSnapshot(
                UpdateStatus.Error,
                CurrentVersion,
                pending.TargetFullRelease.Version.ToString(),
                $"应用更新失败：{ex.Message}",
                0,
                _activeSourceLabel,
                true));
            return false;
        }
    }

    public static void OpenReleasesPage()
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = UpdateFeedPlanner.DefaultReleasesPageUrl,
                UseShellExecute = true,
            });
        }
        catch
        {
        }
    }

    private static UpdateManager CreateManager(UpdateFeedTarget target)
    {
        IUpdateSource source = target.Kind switch
        {
            UpdateSourceKind.CustomWeb => new SimpleWebSource(target.Location),
            UpdateSourceKind.CustomLocalDirectory => new SimpleFileSource(new DirectoryInfo(target.Location)),
            _ => new GithubSource(target.Location, accessToken: null, prerelease: false),
        };
        return new UpdateManager(source);
    }

    private static bool IsVelopackInstalled()
    {
        try
        {
            var manager = new UpdateManager(
                new GithubSource(UpdateFeedPlanner.DefaultGitHubRepoUrl, accessToken: null, prerelease: false));
            return manager.IsInstalled;
        }
        catch
        {
            return false;
        }
    }

    private static string ResolveCurrentVersion()
    {
        var version = typeof(UpdateService).Assembly.GetName().Version;
        return version?.ToString(3) ?? "0.0.0";
    }

    private static string FormatError(Exception? ex)
    {
        if (ex is HttpRequestException or TaskCanceledException)
        {
            return "连接更新服务器失败（可能是网络无法直连 GitHub），可稍后重试、配置自定义更新源或打开发布页手动下载。";
        }

        return ex == null
            ? "检查更新失败，请稍后重试。"
            : $"更新失败：{ex.Message}";
    }

    private UpdateSnapshot Publish(UpdateSnapshot next)
    {
        State = next;
        StateChanged?.Invoke(next);
        return next;
    }
}
