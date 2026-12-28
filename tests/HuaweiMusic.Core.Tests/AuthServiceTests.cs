namespace HuaweiMusic.Core.Tests;

public sealed class AuthServiceTests
{
    private static MusicSession TestSession(
        string token = "token", string? expireTime = "20270101000000")
    {
        return new MusicSession(token, "user", expireTime, new MusicOAuth("rt"));
    }

    private sealed class FakeBackend
    {
        public StoredMusicSession? Stored;

        public bool SaveFails;

        public Exception? VerifyError;

        public Exception? ClearStoredError;

        public TaskCompletionSource? LogoutGate;

        public int SaveCalls;

        public int VerifyCalls;

        public int ClearStoredCalls;

        public int ClearPersonalCalls;

        public int ClearRendererCalls;

        public Func<CancellationToken, Task<MusicSession>> RunLogin { get; set; } =
            _ => Task.FromResult(new MusicSession("token", "user", "20270101000000", new MusicOAuth("rt")));

        public Func<MusicSession, SessionRefreshAction, CancellationToken, Task<MusicSession>>? RunRefresh { get; set; }

        public AuthService Create()
        {
            return new AuthService(
                () => Task.FromResult(Stored),
                session =>
                {
                    SaveCalls++;
                    if (SaveFails)
                    {
                        return Task.FromResult(false);
                    }

                    Stored = session;
                    return Task.FromResult(true);
                },
                () =>
                {
                    ClearStoredCalls++;
                    if (ClearStoredError != null)
                    {
                        throw ClearStoredError;
                    }

                    Stored = null;
                    return Task.CompletedTask;
                },
                token => RunLogin(token),
                candidate =>
                {
                    VerifyCalls++;
                    if (VerifyError != null)
                    {
                        throw VerifyError;
                    }

                    return Task.CompletedTask;
                },
                () =>
                {
                    ClearPersonalCalls++;
                    return LogoutGate?.Task ?? Task.CompletedTask;
                },
                () =>
                {
                    ClearRendererCalls++;
                    return Task.CompletedTask;
                },
                RunRefresh == null ? null : (current, action, token) => RunRefresh(current, action, token));
        }
    }

    [Fact]
    public async Task SuccessfulLoginPersistsAndBecomesAuthenticated()
    {
        var backend = new FakeBackend();
        var service = backend.Create();
        var result = await service.LoginAsync();
        Assert.True(result.Ok);
        var status = result.Value!;
        Assert.True(status.Authenticated);
        Assert.Equal("secure", status.Persistence);
        Assert.Null(status.Notice);
        Assert.Equal(1, backend.VerifyCalls);
        Assert.Equal(1, backend.SaveCalls);
        Assert.Equal(1, backend.ClearPersonalCalls);
        Assert.Equal(1, backend.ClearRendererCalls);
        Assert.Equal(0, backend.ClearStoredCalls);
        Assert.NotNull(backend.Stored);
        Assert.Equal("token", backend.Stored!.Music.Token);
        Assert.Equal("rt", backend.Stored.OAuth!.RefreshToken);
        Assert.True(service.CanSaveQueue);
    }

    [Fact]
    public async Task ConcurrentLoginIsRejected()
    {
        var backend = new FakeBackend();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.RunLogin = async _ =>
        {
            await gate.Task;
            return TestSession();
        };
        var service = backend.Create();
        var first = service.LoginAsync();
        var second = await service.LoginAsync();
        Assert.False(second.Ok);
        Assert.Equal("登录已在进行中。", second.Error!.Message);
        Assert.False(second.Error!.Retryable);
        gate.SetResult();
        await first;
    }

    [Fact]
    public async Task LoginDuringLogoutIsRejected()
    {
        var backend = new FakeBackend
        {
            LogoutGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var service = backend.Create();
        var logout = service.LogoutAsync();
        var login = await service.LoginAsync();
        Assert.False(login.Ok);
        Assert.Equal("退出登录正在进行，请稍后重试。", login.Error!.Message);
        Assert.True(login.Error!.Retryable);
        backend.LogoutGate!.SetResult();
        var logoutResult = await logout;
        Assert.True(logoutResult.Ok);
        Assert.True((await service.LoginAsync()).Ok);
    }

    [Fact]
    public async Task LogoutDuringLoginIsRejected()
    {
        var backend = new FakeBackend();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.RunLogin = async _ =>
        {
            await gate.Task;
            return TestSession();
        };
        var service = backend.Create();
        var login = service.LoginAsync();
        var logout = await service.LogoutAsync();
        Assert.False(logout.Ok);
        Assert.Equal("登录正在进行，完成后再退出。", logout.Error!.Message);
        gate.SetResult();
        await login;
    }

    [Fact]
    public async Task ConcurrentLogoutIsRejected()
    {
        var backend = new FakeBackend
        {
            LogoutGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var service = backend.Create();
        var first = service.LogoutAsync();
        var second = await service.LogoutAsync();
        Assert.False(second.Ok);
        Assert.Equal("退出登录正在进行。", second.Error!.Message);
        backend.LogoutGate!.SetResult();
        Assert.True((await first).Ok);
    }

    [Fact]
    public async Task FailedReplacementPreservesExistingSession()
    {
        var backend = new FakeBackend();
        var service = backend.Create();
        Assert.True((await service.LoginAsync()).Ok);
        var previous = backend.Stored;
        backend.SaveFails = true;
        var second = await service.LoginAsync();
        Assert.False(second.Ok);
        Assert.Equal("新会话无法安全保存，已保留现有登录状态。", second.Error!.Message);
        var status = service.Status().Value!;
        Assert.True(status.Authenticated);
        Assert.Equal("secure", status.Persistence);
        Assert.Same(previous, backend.Stored);
    }

    [Fact]
    public async Task FirstLoginMayRemainMemoryOnlyWhenPersistenceFails()
    {
        var backend = new FakeBackend { SaveFails = true };
        var service = backend.Create();
        var result = await service.LoginAsync();
        Assert.True(result.Ok);
        var status = result.Value!;
        Assert.True(status.Authenticated);
        Assert.Equal("memory-only", status.Persistence);
        Assert.Equal("系统安全存储不可用，退出后需重新登录。", status.Notice);
        Assert.Null(backend.Stored);
    }

    [Fact]
    public async Task VerifyFailureFailsLoginWithoutPersisting()
    {
        var backend = new FakeBackend
        {
            VerifyError = new InvalidOperationException("音乐只读请求失败（HTTP 400）"),
        };
        var service = backend.Create();
        var result = await service.LoginAsync();
        Assert.False(result.Ok);
        Assert.Equal("音乐只读请求失败（HTTP 400）", result.Error!.Message);
        Assert.Null(backend.Stored);
        Assert.Equal(0, backend.SaveCalls);
    }

    [Fact]
    public async Task LoginAfterFailedLoginIsAllowed()
    {
        var backend = new FakeBackend
        {
            VerifyError = new InvalidOperationException("音乐只读请求失败（HTTP 400）"),
        };
        var service = backend.Create();
        Assert.False((await service.LoginAsync()).Ok);
        backend.VerifyError = null;
        Assert.True((await service.LoginAsync()).Ok);
    }

    [Fact]
    public async Task RestoreRecoversStoredSession()
    {
        var backend = new FakeBackend
        {
            Stored = new StoredMusicSession(
                1,
                new StoredMusicCredential("token", "user", "20270101000000"),
                new StoredOAuthCredential("rt")),
        };
        var service = backend.Create();
        await service.RestoreAsync();
        var status = service.Status().Value!;
        Assert.True(status.Authenticated);
        Assert.Equal("20270101000000", status.MusicExpireTime);
        Assert.Equal("secure", status.Persistence);
        Assert.True(service.CanSaveQueue);
    }

    [Fact]
    public async Task CancelLoginWithoutActiveFlowFails()
    {
        var service = new FakeBackend().Create();
        var result = service.CancelLogin();
        Assert.False(result.Ok);
        Assert.Equal(ErrorKind.Invalid, result.Error!.Kind);
        Assert.Equal("当前没有进行中的登录。", result.Error!.Message);
        Assert.False(result.Error!.Retryable);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task CancelLoginSignalsTheRunningFlow()
    {
        var backend = new FakeBackend();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        backend.RunLogin = async token =>
        {
            await gate.Task;
            if (token.IsCancellationRequested)
            {
                throw new InvalidOperationException("用户取消登录");
            }

            throw new InvalidOperationException("登录等待超时，请重新发起");
        };
        var service = backend.Create();
        var login = service.LoginAsync();
        var cancel = service.CancelLogin();
        Assert.True(cancel.Ok);
        gate.SetResult();
        var result = await login;
        Assert.False(result.Ok);
        Assert.Equal("用户取消登录", result.Error!.Message);
    }

    [Fact]
    public async Task LogoutClearsSessionAndStorage()
    {
        var backend = new FakeBackend();
        var service = backend.Create();
        Assert.True((await service.LoginAsync()).Ok);
        var logout = await service.LogoutAsync();
        Assert.True(logout.Ok);
        Assert.Null(backend.Stored);
        Assert.Equal(1, backend.ClearStoredCalls);
        Assert.False(service.Status().Value!.Authenticated);
        Assert.True(service.CanSaveQueue);
    }

    [Fact]
    public async Task LogoutFailureKeepsSessionAndAllowsRetry()
    {
        var backend = new FakeBackend { ClearStoredError = new IOException("disk unavailable") };
        var service = backend.Create();
        Assert.True((await service.LoginAsync()).Ok);
        var failed = await service.LogoutAsync();
        Assert.False(failed.Ok);
        Assert.Equal("disk unavailable", failed.Error!.Message);
        Assert.True(service.Status().Value!.Authenticated);
        backend.ClearStoredError = null;
        Assert.True((await service.LogoutAsync()).Ok);
        Assert.False(service.Status().Value!.Authenticated);
    }

    [Fact]
    public async Task ExpiredFailureMapsOnlyProviderRejectionsOfExpiredSessions()
    {
        var backend = new FakeBackend();
        var service = backend.Create();
        var providerError = new ProviderException("音乐只读请求", 200);
        Assert.Null(service.ExpiredFailure(providerError));
        Assert.True((await service.LoginAsync()).Ok);
        Assert.Null(service.ExpiredFailure(providerError));
        backend.SaveFails = false;
        backend.RunLogin = _ => Task.FromResult(new MusicSession("token", "user", "20200101000000", null));
        var expiredLogin = await service.LoginAsync();
        Assert.True(expiredLogin.Ok);
        var mapped = service.ExpiredFailure(providerError);
        Assert.NotNull(mapped);
        Assert.Equal(ErrorKind.Auth, mapped!.Kind);
        Assert.Equal("音乐登录已过期，请重新扫码登录。", mapped!.Message);
        Assert.False(mapped!.Retryable);
        Assert.Equal("session-expired", mapped!.Code);
        Assert.Null(service.ExpiredFailure(new InvalidOperationException("网络问题")));

        backend.RunLogin = _ => Task.FromResult(TestSession());
        Assert.True((await service.LoginAsync()).Ok);
        var unauthorized = new ProviderException("音乐只读请求", 401);
        Assert.Equal("session-expired", service.ExpiredFailure(unauthorized)?.Code);

        using var expiredJson = System.Text.Json.JsonDocument.Parse(
            "{\"result\":{\"resultCode\":\"1001\",\"resultDesc\":\"token已过期\"}}");
        var rejectedByDesc = new ProviderException("音乐只读请求", 200, expiredJson.RootElement);
        Assert.Equal("1001", rejectedByDesc.Code);
        Assert.Equal("token已过期", rejectedByDesc.Description);
        Assert.Equal("session-expired", service.ExpiredFailure(rejectedByDesc)?.Code);
    }

    [Fact]
    public async Task RefreshReplacesSessionWithoutClearingAccountDataAndIsSingleFlight()
    {
        var refreshCalls = 0;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new FakeBackend
        {
            Stored = new StoredMusicSession(
                1,
                new StoredMusicCredential("old-token", "user-1", "20200101000000"),
                new StoredOAuthCredential("old-rt")),
            RunRefresh = async (current, action, _) =>
            {
                Interlocked.Increment(ref refreshCalls);
                Assert.Equal(SessionRefreshAction.SilentReauth, action);
                await gate.Task;
                return new MusicSession(
                    "new-token",
                    null,
                    "20990101000000",
                    new MusicOAuth("new-rt", "new-at", 2_000_000_000_000));
            },
        };
        var service = backend.Create();
        await service.RestoreAsync();

        var sessionChangedCount = 0;
        service.SessionChanged += () => sessionChangedCount++;

        var first = service.RefreshAsync();
        var second = service.RefreshAsync();
        Assert.Same(first, second);
        Assert.True(service.RefreshInProgress);
        Assert.False(service.CanSaveQueue);

        var loginDuringRefresh = await service.LoginAsync();
        Assert.False(loginDuringRefresh.Ok);
        Assert.True(loginDuringRefresh.Error!.Retryable);

        var logoutDuringRefresh = await service.LogoutAsync();
        Assert.False(logoutDuringRefresh.Ok);
        Assert.True(logoutDuringRefresh.Error!.Retryable);

        gate.SetResult();
        var result = await first;
        Assert.True(result.Ok);
        Assert.Equal(1, refreshCalls);
        Assert.Equal(1, sessionChangedCount);
        Assert.Equal(0, backend.ClearPersonalCalls);
        Assert.Equal(0, backend.ClearRendererCalls);
        Assert.Equal(1, backend.VerifyCalls);
        Assert.Equal(1, backend.SaveCalls);
        Assert.Equal("new-token", service.CurrentSession!.Token);
        Assert.Equal("user-1", service.CurrentSession.SnsUserID);
        Assert.Equal("new-at", backend.Stored!.OAuth!.AccessToken);
        Assert.True(service.CanSaveQueue);
    }

    [Fact]
    public async Task RefreshFailurePreservesPreviousSessionAndStorage()
    {
        var backend = new FakeBackend
        {
            Stored = new StoredMusicSession(
                1,
                new StoredMusicCredential("old-token", "user-1", "20200101000000"),
                new StoredOAuthCredential("old-rt")),
            RunRefresh = (_, _, _) => Task.FromException<MusicSession>(new InvalidOperationException("静默授权超时")),
        };
        var service = backend.Create();
        await service.RestoreAsync();

        var result = await service.RefreshAsync();
        Assert.False(result.Ok);
        Assert.Equal(ErrorKind.Auth, result.Error!.Kind);
        Assert.Equal("refresh-failed", result.Error.Code);
        Assert.Contains("静默授权超时", result.Error.Message);
        Assert.Equal("old-token", service.CurrentSession!.Token);
        Assert.Equal("old-token", backend.Stored!.Music.Token);
        Assert.Equal(0, backend.SaveCalls);
    }

    [Fact]
    public async Task RefreshPreservesMemoryOnlyPersistenceWithoutSaving()
    {
        var backend = new FakeBackend
        {
            SaveFails = true,
            RunLogin = _ => Task.FromResult(new MusicSession("old-token", "user-1", "20200101000000", new MusicOAuth("rt"))),
            RunRefresh = (_, _, _) => Task.FromResult(new MusicSession("new-token", "user-1", "20990101000000", new MusicOAuth("rt2"))),
        };
        var service = backend.Create();
        Assert.True((await service.LoginAsync()).Ok);
        Assert.Equal("memory-only", service.Status().Value!.Persistence);
        var savesAfterLogin = backend.SaveCalls;

        var refreshed = await service.RefreshAsync();
        Assert.True(refreshed.Ok);
        Assert.Equal("memory-only", refreshed.Value!.Persistence);
        Assert.Equal("new-token", service.CurrentSession!.Token);
        Assert.Equal(savesAfterLogin, backend.SaveCalls);
    }

    [Fact]
    public async Task ExpiredFailureNotifiesSessionExpiredDetected()
    {
        var backend = new FakeBackend();
        var service = backend.Create();
        Assert.True((await service.LoginAsync()).Ok);

        var notified = 0;
        service.SessionExpiredDetected += () => notified++;
        var mapped = service.ExpiredFailure(new ProviderException("音乐只读请求", 401));
        Assert.NotNull(mapped);
        Assert.Equal(1, notified);
    }

    [Fact]
    public async Task UpdateProfilePersistsAndNotifiesWithoutClearingSession()
    {
        var backend = new FakeBackend();
        var service = backend.Create();
        Assert.True((await service.LoginAsync()).Ok);

        var profileChanged = 0;
        var sessionChanged = 0;
        service.ProfileChanged += () => profileChanged++;
        service.SessionChanged += () => sessionChanged++;

        await service.UpdateProfileAsync(new UserProfile("林间听雨", "https://example.com/u.png"));
        Assert.Equal(1, profileChanged);
        Assert.Equal(0, sessionChanged);
        Assert.Equal("林间听雨", service.CurrentSession!.Profile!.Nickname);
        Assert.Equal("https://example.com/u.png", service.CurrentSession.Profile.AvatarUrl);
        Assert.Equal("林间听雨", backend.Stored!.Profile!.Nickname);
        Assert.Equal("https://example.com/u.png", backend.Stored.Profile.AvatarUrl);
    }
}
