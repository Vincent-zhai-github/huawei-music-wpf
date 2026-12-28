namespace HuaweiMusic.Core;

public delegate Task<StoredMusicSession?> LoadStoredSession();

public delegate Task<bool> SaveStoredSession(StoredMusicSession session);

public delegate Task ClearStoredSession();

public delegate Task<MusicSession> RunLoginFlow(CancellationToken cancellationToken);

public delegate Task<MusicSession> RunRefreshFlow(
    MusicSession current, SessionRefreshAction action, CancellationToken cancellationToken);

public delegate Task VerifySession(MusicSession candidate);

public delegate Task ClearAccountData();

public sealed record AuthStatusInfo(
    bool Authenticated,
    string? MusicExpireTime,
    string Persistence,
    string? Notice);

public sealed class AuthService(
    LoadStoredSession loadStoredSession,
    SaveStoredSession saveStoredSession,
    ClearStoredSession clearStoredSession,
    RunLoginFlow runLoginFlow,
    VerifySession verifySession,
    ClearAccountData clearPersonalData,
    ClearAccountData clearRendererData,
    RunRefreshFlow? runRefreshFlow = null)
{
    private readonly SessionEpoch _epoch = new();

    private MusicSession? _session;

    private Task<MusicSession>? _loginTask;

    private CancellationTokenSource? _loginCancellation;

    private Task<Result<AuthStatusInfo>>? _refreshTask;

    private CancellationTokenSource? _refreshCancellation;

    private string _persistence = "secure";

    public bool CanSaveQueue => _loginTask == null && _refreshTask == null && !_epoch.IsTransitioning();

    public bool LoginInProgress => _loginTask != null;

    public bool RefreshInProgress => _refreshTask != null;

    public bool IsTransitioning => _epoch.IsTransitioning();

    public long EpochVersion => _epoch.Capture();

    public bool IsEpochCurrent(long captured) => _epoch.IsCurrent(captured);

    public event Action? SessionChanged;

    public event Action? ProfileChanged;

    public event Action? SessionExpiredDetected;

    private void RaiseSessionChanged()
    {
        SessionChanged?.Invoke();
    }

    private void RaiseProfileChanged()
    {
        ProfileChanged?.Invoke();
    }

    public MusicSession? CurrentSession => _session;

    public async Task RestoreAsync()
    {
        var stored = await loadStoredSession().ConfigureAwait(false);
        _session = stored == null
            ? null
            : new MusicSession(
                stored.Music.Token,
                stored.Music.SnsUserID,
                stored.Music.ExpireTime,
                stored.OAuth == null
                    ? null
                    : new MusicOAuth(stored.OAuth.RefreshToken, stored.OAuth.AccessToken, stored.OAuth.AccessExpiresAt),
                stored.Music.DeviceId,
                stored.Profile == null
                    ? null
                    : new UserProfile(stored.Profile.Nickname, stored.Profile.AvatarUrl));
        _persistence = "secure";
    }

    public Result<AuthStatusInfo> Status()
    {
        return Result<AuthStatusInfo>.Success(new AuthStatusInfo(
            _session != null,
            _session?.ExpireTime,
            _persistence,
            _session != null && _persistence == "memory-only" ? "系统安全存储不可用，退出后需重新登录。" : null));
    }

    public async Task<Result<AuthStatusInfo>> LoginAsync(CancellationToken cancellationToken = default)
    {
        if (_epoch.IsTransitioning())
        {
            return Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Unknown, "退出登录正在进行，请稍后重试。", true));
        }

        if (_loginTask != null)
        {
            return Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Unknown, "登录已在进行中。", false));
        }

        if (_refreshTask != null)
        {
            return Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Unknown, "自动续期正在进行，请稍后重试。", true));
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _loginCancellation = cancellation;
        var login = RunLoginAsync(cancellation.Token);
        _loginTask = login;
        try
        {
            await login.ConfigureAwait(false);
            return Result<AuthStatusInfo>.Success(Status().Value!);
        }
        catch (Exception error)
        {
            return Result<AuthStatusInfo>.Failure(AppResult.ErrorFrom(error));
        }
        finally
        {
            _loginTask = null;
            _loginCancellation = null;
            cancellation.Dispose();
        }
    }

    public Result<object?> CancelLogin()
    {
        var cancellation = _loginCancellation;
        if (_loginTask == null || cancellation == null)
        {
            return Result<object?>.Failure(
                new AppError(ErrorKind.Invalid, "当前没有进行中的登录。", false));
        }

        cancellation.Cancel();
        return Result<object?>.Success(null);
    }

    public void CancelRefresh()
    {
        _refreshCancellation?.Cancel();
    }

    public Task<Result<AuthStatusInfo>> RefreshAsync(
        bool forceExpired = false, CancellationToken cancellationToken = default)
    {
        if (_refreshTask is { } inFlight)
        {
            return inFlight;
        }

        if (_session == null)
        {
            return Task.FromResult(Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Auth, "当前未登录。", false)));
        }

        if (_epoch.IsTransitioning())
        {
            return Task.FromResult(Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Unknown, "会话切换正在进行，请稍后重试。", true)));
        }

        if (_loginTask != null)
        {
            return Task.FromResult(Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Unknown, "登录已在进行中。", false)));
        }

        if (runRefreshFlow == null)
        {
            return Task.FromResult(Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Auth, "未配置自动续期流程。", false, "refresh-unavailable")));
        }

        var current = _session;
        var action = SessionRefresh.Decide(current, forceExpired);
        if (action == SessionRefreshAction.None)
        {
            return Task.FromResult(Result<AuthStatusInfo>.Success(Status().Value!));
        }

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _refreshCancellation = cancellation;
        var task = RunRefreshAsync(current, action, cancellation);
        _refreshTask = task;
        return task;
    }

    public async Task<Result<object?>> LogoutAsync()
    {
        if (_loginTask != null)
        {
            return Result<object?>.Failure(
                new AppError(ErrorKind.Unknown, "登录正在进行，完成后再退出。", true));
        }

        if (_refreshTask != null)
        {
            return Result<object?>.Failure(
                new AppError(ErrorKind.Unknown, "自动续期正在进行，完成后再退出。", true));
        }

        if (_epoch.IsTransitioning())
        {
            return Result<object?>.Failure(
                new AppError(ErrorKind.Unknown, "退出登录正在进行。", true));
        }

        _epoch.BeginTransition();
        try
        {
            await clearPersonalData().ConfigureAwait(false);
            await clearRendererData().ConfigureAwait(false);
            await clearStoredSession().ConfigureAwait(false);
            _session = null;
            RaiseSessionChanged();
            return Result<object?>.Success(null);
        }
        catch (Exception error)
        {
            return Result<object?>.Failure(AppResult.ErrorFrom(error));
        }
        finally
        {
            _epoch.EndTransition();
        }
    }

    public AppError? ExpiredFailure(Exception error)
    {
        if (error is not ProviderException provider || _session == null)
        {
            return null;
        }

        if (SessionExpiry.MusicSessionExpired(_session.ExpireTime)
            || provider.Status == 401
            || IsSessionRejectedDescription(provider.Description))
        {
            SessionExpiredDetected?.Invoke();
            return new AppError(ErrorKind.Auth, "音乐登录已过期，请重新扫码登录。", false, "session-expired");
        }

        return null;
    }

    private static bool IsSessionRejectedDescription(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return false;
        }

        return description.Contains("过期", StringComparison.Ordinal)
            || description.Contains("失效", StringComparison.Ordinal)
            || description.Contains("未登录", StringComparison.Ordinal)
            || description.Contains("token", StringComparison.OrdinalIgnoreCase)
            || description.Contains("session", StringComparison.OrdinalIgnoreCase);
    }

    public async Task UpdateProfileAsync(UserProfile profile)
    {
        var current = _session;
        if (current == null || _epoch.IsTransitioning())
        {
            return;
        }

        var merged = AuthProtocol.MergeProfiles(profile, current.Profile);
        if (merged == null || Equals(merged, current.Profile))
        {
            return;
        }

        var updated = current with { Profile = merged };
        if (_persistence != "memory-only")
        {
            try
            {
                await saveStoredSession(ToStored(updated)).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        if (ReferenceEquals(_session, current))
        {
            _session = updated;
            RaiseProfileChanged();
        }
    }

    private async Task<MusicSession> RunLoginAsync(CancellationToken cancellationToken)
    {
        var session = await runLoginFlow(cancellationToken).ConfigureAwait(false);
        var candidate = new MusicSession(
            session.Token, session.SnsUserID, session.ExpireTime, session.Oauth, session.DeviceId, session.Profile);
        await verifySession(candidate).ConfigureAwait(false);
        var previous = _session;
        _epoch.BeginTransition();
        try
        {
            await clearPersonalData().ConfigureAwait(false);
            await clearRendererData().ConfigureAwait(false);
            var persisted = false;
            try
            {
                persisted = await saveStoredSession(ToStored(candidate)).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                persisted = false;
                try
                {
                    File.WriteAllText(
                        Path.Combine(Path.GetTempPath(), "huawei-music-save-failure.log"),
                        $"{DateTime.Now:O} {error.GetType().FullName}: {error.Message}{Environment.NewLine}{error.StackTrace}");
                }
                catch
                {
                }
            }

            var outcome = SessionTransition.Outcome(previous != null, persisted);
            if (outcome == SessionSaveOutcome.Preserve)
            {
                throw new InvalidOperationException("新会话无法安全保存，已保留现有登录状态。");
            }

            _persistence = outcome == SessionSaveOutcome.MemoryOnly ? "memory-only" : "secure";
            _session = candidate;
            RaiseSessionChanged();
            return candidate;
        }
        finally
        {
            _epoch.EndTransition();
        }
    }

    private async Task<Result<AuthStatusInfo>> RunRefreshAsync(
        MusicSession current, SessionRefreshAction action, CancellationTokenSource cancellation)
    {
        try
        {
            var refreshed = await runRefreshFlow!(current, action, cancellation.Token).ConfigureAwait(false);
            var candidate = new MusicSession(
                refreshed.Token,
                refreshed.SnsUserID ?? current.SnsUserID,
                refreshed.ExpireTime,
                refreshed.Oauth ?? current.Oauth,
                refreshed.DeviceId ?? current.DeviceId,
                AuthProtocol.MergeProfiles(refreshed.Profile, current.Profile));
            await verifySession(candidate).ConfigureAwait(false);
            _epoch.BeginTransition();
            try
            {
                if (_persistence != "memory-only")
                {
                    var persisted = false;
                    try
                    {
                        persisted = await saveStoredSession(ToStored(candidate)).ConfigureAwait(false);
                    }
                    catch (Exception error)
                    {
                        persisted = false;
                        try
                        {
                            File.WriteAllText(
                                Path.Combine(Path.GetTempPath(), "huawei-music-save-failure.log"),
                                $"{DateTime.Now:O} {error.GetType().FullName}: {error.Message}{Environment.NewLine}{error.StackTrace}");
                        }
                        catch
                        {
                        }
                    }

                    if (!persisted)
                    {
                        throw new InvalidOperationException("续期会话无法安全保存，已保留现有登录状态。");
                    }
                }

                _session = candidate;
                RaiseSessionChanged();
                return Result<AuthStatusInfo>.Success(Status().Value!);
            }
            finally
            {
                _epoch.EndTransition();
            }
        }
        catch (Exception error)
        {
            var detail = AppResult.ErrorFrom(error).Message;
            return Result<AuthStatusInfo>.Failure(
                new AppError(ErrorKind.Auth, $"自动续期失败：{detail}", false, "refresh-failed"));
        }
        finally
        {
            _refreshTask = null;
            _refreshCancellation = null;
            cancellation.Dispose();
        }
    }

    private static StoredMusicSession ToStored(MusicSession candidate)
    {
        return new StoredMusicSession(
            1,
            new StoredMusicCredential(candidate.Token, candidate.SnsUserID, candidate.ExpireTime, candidate.DeviceId),
            candidate.Oauth == null
                ? null
                : new StoredOAuthCredential(
                    candidate.Oauth.RefreshToken,
                    candidate.Oauth.AccessToken,
                    candidate.Oauth.AccessExpiresAt),
            candidate.Profile == null
                ? null
                : new StoredUserProfile(candidate.Profile.Nickname, candidate.Profile.AvatarUrl));
    }
}
