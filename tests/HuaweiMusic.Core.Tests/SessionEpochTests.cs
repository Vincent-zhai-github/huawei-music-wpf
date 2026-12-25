namespace HuaweiMusic.Core.Tests;

public sealed class SessionEpochTests
{
    [Fact]
    public void PendingAuthenticatedResultBecomesStaleAfterLogoutOrAccountReplacement()
    {
        var epoch = new SessionEpoch();
        var requestEpoch = epoch.Capture();
        Assert.True(epoch.IsCurrent(requestEpoch));
        epoch.Advance();
        Assert.False(epoch.IsCurrent(requestEpoch));
    }

    [Fact]
    public void RequestsRemainValidWhileTheirAccountSessionIsUnchanged()
    {
        var epoch = new SessionEpoch();
        var requestEpoch = epoch.Capture();
        Assert.True(epoch.IsCurrent(requestEpoch));
        Assert.True(epoch.IsCurrent(requestEpoch));
    }

    [Fact]
    public void LogoutInvalidatesRequestsAsSoonAsCleanupStarts()
    {
        var epoch = new SessionEpoch();
        var requestEpoch = epoch.Capture();
        epoch.Advance();
        Assert.False(epoch.IsCurrent(requestEpoch));
    }

    [Fact]
    public void LogoutInvalidatesRequestsStartedWhileCleanupIsPendingWhenCleanupCommits()
    {
        var epoch = new SessionEpoch();
        epoch.BeginTransition();
        var requestDuringLogout = epoch.Capture();
        Assert.True(epoch.IsTransitioning());
        Assert.False(epoch.IsCurrent(requestDuringLogout));
        epoch.EndTransition();
        Assert.False(epoch.IsCurrent(requestDuringLogout));
    }

    [Fact]
    public void LoginCanDetectAndRefuseToStartDuringLogoutCleanup()
    {
        var epoch = new SessionEpoch();
        Assert.False(epoch.IsTransitioning());
        epoch.BeginTransition();
        Assert.True(epoch.IsTransitioning());
        epoch.EndTransition();
        Assert.False(epoch.IsTransitioning());
    }

    [Fact]
    public void FailedLogoutResumesPreservedSessionWithoutRevivingEarlierRequests()
    {
        var epoch = new SessionEpoch();
        var requestBeforeLogout = epoch.Capture();
        epoch.BeginTransition();
        Assert.False(epoch.IsCurrent(requestBeforeLogout));
        epoch.EndTransition();
        Assert.False(epoch.IsTransitioning());
        Assert.False(epoch.IsCurrent(requestBeforeLogout));
        Assert.True(epoch.IsCurrent(epoch.Capture()));
    }
}
