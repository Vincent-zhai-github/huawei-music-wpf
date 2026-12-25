using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class SessionRefreshTests
{
    private const string ExpirySample = "20261222120000";

    private static readonly long ExpiryBound = SessionExpiry.MusicExpiryBound(ExpirySample)!.Value;

    [Fact]
    public void DecideReturnsNoneWithoutSessionOrOutsideNearExpiryWindow()
    {
        Assert.Equal(SessionRefreshAction.None, SessionRefresh.Decide(null));

        var session = new MusicSession("token", "user", ExpirySample, new MusicOAuth("rt", "at", ExpiryBound));
        Assert.Equal(
            SessionRefreshAction.None,
            SessionRefresh.Decide(session, forceExpired: false, nowMs: ExpiryBound - SessionRefresh.NearExpiryWindowMs - 1));
    }

    [Fact]
    public void DecideReturnsLoginexOnlyWhenAccessTokenIsStillValid()
    {
        var now = ExpiryBound - SessionRefresh.NearExpiryWindowMs + 1000;
        var session = new MusicSession("token", "user", ExpirySample, new MusicOAuth("rt", "at", now + 60_000));
        Assert.Equal(SessionRefreshAction.LoginexOnly, SessionRefresh.Decide(session, forceExpired: false, nowMs: now));

        var fresh = new MusicSession("token", "user", "20990101000000", new MusicOAuth("rt", "at", now + 60_000));
        Assert.Equal(SessionRefreshAction.LoginexOnly, SessionRefresh.Decide(fresh, forceExpired: true, nowMs: now));
    }

    [Fact]
    public void DecideReturnsSilentReauthWhenAccessTokenIsMissingOrExpired()
    {
        var now = ExpiryBound + 1000;
        var noOAuth = new MusicSession("token", "user", ExpirySample, null);
        Assert.Equal(SessionRefreshAction.SilentReauth, SessionRefresh.Decide(noOAuth, nowMs: now));

        var noAt = new MusicSession("token", "user", ExpirySample, new MusicOAuth("rt"));
        Assert.Equal(SessionRefreshAction.SilentReauth, SessionRefresh.Decide(noAt, nowMs: now));

        var expiredAt = new MusicSession("token", "user", ExpirySample, new MusicOAuth("rt", "at", now - 1));
        Assert.Equal(SessionRefreshAction.SilentReauth, SessionRefresh.Decide(expiredAt, nowMs: now));

        var boundaryAt = new MusicSession("token", "user", ExpirySample, new MusicOAuth("rt", "at", now));
        Assert.Equal(SessionRefreshAction.SilentReauth, SessionRefresh.Decide(boundaryAt, nowMs: now));
    }

    [Fact]
    public void SilentPromptNoneAttemptIncludesPromptParameterOnlyWhenRequested()
    {
        var interactive = AuthProtocol.CreateAttempt();
        Assert.DoesNotContain("prompt=none", interactive.AuthorizeUrl, StringComparison.Ordinal);

        var silent = AuthProtocol.CreateAttempt(silentPromptNone: true);
        Assert.Contains("prompt=none", silent.AuthorizeUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void ComputeAccessExpiresAtAppliesSafetyMarginAndRejectsInvalidValues()
    {
        const long now = 1_700_000_000_000;
        using var numeric = JsonDocument.Parse("{\"expires_in\":3600}");
        Assert.Equal(now + 3540_000, AuthProtocol.ComputeAccessExpiresAt(numeric.RootElement, now));

        using var stringNumeric = JsonDocument.Parse("{\"expires_in\":\"120\"}");
        Assert.Equal(now + 60_000, AuthProtocol.ComputeAccessExpiresAt(stringNumeric.RootElement, now));

        using var shortLived = JsonDocument.Parse("{\"expires_in\":30}");
        Assert.Equal(now, AuthProtocol.ComputeAccessExpiresAt(shortLived.RootElement, now));

        foreach (var raw in new[] { "{}", "{\"expires_in\":0}", "{\"expires_in\":-10}", "{\"expires_in\":\"bad\"}" })
        {
            using var invalid = JsonDocument.Parse(raw);
            Assert.Null(AuthProtocol.ComputeAccessExpiresAt(invalid.RootElement, now));
        }
    }
}
