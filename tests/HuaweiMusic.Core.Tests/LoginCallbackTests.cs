namespace HuaweiMusic.Core.Tests;

public sealed class LoginCallbackTests
{
    private static string CallbackUrl(LoginAttempt attempt)
    {
        return $"{attempt.RedirectUri}?code=synthetic-code&state={attempt.State}";
    }

    [Fact]
    public async Task CallbackSettlesOnceAndIgnoresLaterCloseOrDuplicateCallbackEvents()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var flow = new LoginCallback(attempt);
        Assert.True(flow.Accept(CallbackUrl(attempt)));
        Assert.True(flow.Settled);
        Assert.False(flow.Reject(new InvalidOperationException("登录窗口已关闭")));
        Assert.False(flow.Accept(CallbackUrl(attempt)));
        Assert.Equal("synthetic-code", await flow.Promise);
        Assert.True(attempt.Consumed);
    }

    [Fact]
    public async Task CloseOrTimeoutSettlesOnceAndPreventsLaterCallbackConsumption()
    {
        foreach (var message in new[] { "登录窗口已关闭", "登录等待超时，请重新发起" })
        {
            var attempt = AuthProtocol.CreateAttempt();
            var flow = new LoginCallback(attempt);
            var expected = new InvalidOperationException(message);
            Assert.True(flow.Reject(expected));
            Assert.False(flow.Reject(new InvalidOperationException("other terminal event")));
            Assert.False(flow.Accept(CallbackUrl(attempt)));
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => flow.Promise);
            Assert.Same(expected, failure);
            Assert.False(attempt.Consumed);
        }
    }

    [Fact]
    public async Task InvalidStateAtTheExactCallbackDestinationFailsClosedAndSettlesTheFlow()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var flow = new LoginCallback(attempt);
        var invalidUrl = $"{attempt.RedirectUri}?code=synthetic-code&state=wrong";
        Assert.True(flow.Accept(invalidUrl));
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => flow.Promise);
        Assert.Contains("state", failure.Message);
        Assert.False(attempt.Consumed);
        Assert.True(flow.Settled);
        Assert.False(flow.Accept(CallbackUrl(attempt)));
    }

    [Fact]
    public async Task LoadFailureIsSanitizedUnlessCallbackOrCancellationAlreadySettled()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var flow = new LoginCallback(attempt);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => LoginFlow.LoginLoadFailure(flow));
        Assert.Equal(LoginFlow.LoadFailureMessage, failure.Message);
        Assert.DoesNotContain(attempt.State, failure.Message);
        Assert.DoesNotContain(attempt.AuthorizeUrl, failure.Message);

        var callbackAttempt = AuthProtocol.CreateAttempt();
        var flowWithCallback = new LoginCallback(callbackAttempt);
        flowWithCallback.Accept(CallbackUrl(callbackAttempt));
        Assert.Equal("synthetic-code", await LoginFlow.LoginLoadFailure(flowWithCallback));

        var closeFirst = new LoginCallback(AuthProtocol.CreateAttempt());
        var closed = new InvalidOperationException("登录窗口已关闭");
        closeFirst.Reject(closed);
        var same = await Assert.ThrowsAsync<InvalidOperationException>(
            () => LoginFlow.LoginLoadFailure(closeFirst));
        Assert.Same(closed, same);
    }

    [Fact]
    public async Task ClosingOrTimingOutReleasesLoginWhileLoadUrlIsStillPending()
    {
        foreach (var message in new[] { "登录窗口已关闭", "登录等待超时，请重新发起" })
        {
            var flow = new LoginCallback(AuthProtocol.CreateAttempt());
            var waiting = LoginFlow.WaitForLoginPage(NeverFinished, flow);
            var expected = new InvalidOperationException(message);
            flow.Reject(expected);
            var same = await Assert.ThrowsAsync<InvalidOperationException>(() => waiting);
            Assert.Same(expected, same);
        }
    }

    [Fact]
    public async Task CallbackCanWinWhileLoadUrlRemainsPending()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var flow = new LoginCallback(attempt);
        var waiting = LoginFlow.WaitForLoginPage(NeverFinished, flow);
        flow.Accept(CallbackUrl(attempt));
        Assert.Equal("synthetic-code", await waiting);
    }

    [Fact]
    public async Task LoadUrlFailureReturnsSanitizedErrorWithoutWaitingForCallback()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var flow = new LoginCallback(attempt);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => LoginFlow.WaitForLoginPage(
                () => Task.FromException(new InvalidOperationException($"failed URL {attempt.AuthorizeUrl}")),
                flow));
        Assert.Equal(LoginFlow.LoadFailureMessage, failure.Message);
        Assert.DoesNotContain(attempt.State, failure.Message);
        Assert.DoesNotContain(attempt.AuthorizeUrl, failure.Message);
    }

    [Fact]
    public async Task SuccessfulLoadLeavesTheFlowWaitingForTheCallback()
    {
        var attempt = AuthProtocol.CreateAttempt();
        var flow = new LoginCallback(attempt);
        var waiting = LoginFlow.WaitForLoginPage(() => Task.CompletedTask, flow);
        Assert.Null(await waiting);
        Assert.False(flow.Settled);
    }

    [Fact]
    public async Task CancellationDuringProxySetupPreventsShowingOrLoadingTheLoginPage()
    {
        var flow = new LoginCallback(AuthProtocol.CreateAttempt());
        var configuration = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var shown = false;
        var loaded = false;
        var page = LoginFlow.PrepareLoginPage(
            () => configuration.Task,
            () => shown = true,
            () => { loaded = true; return Task.CompletedTask; },
            flow);
        var waiting = LoginFlow.WaitForLoginPage(() => page, flow);
        var cancelled = new InvalidOperationException("登录窗口已关闭");
        flow.Reject(cancelled);
        var waitingFailure = await Assert.ThrowsAsync<InvalidOperationException>(() => waiting);
        Assert.Same(cancelled, waitingFailure);
        configuration.SetResult();
        var pageFailure = await Assert.ThrowsAsync<InvalidOperationException>(() => page);
        Assert.Same(cancelled, pageFailure);
        Assert.False(shown);
        Assert.False(loaded);
    }

    private static Task NeverFinished()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously).Task;
    }
}
