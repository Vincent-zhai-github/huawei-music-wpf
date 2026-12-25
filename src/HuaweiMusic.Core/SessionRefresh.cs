namespace HuaweiMusic.Core;

public enum SessionRefreshAction
{
    None,
    LoginexOnly,
    SilentReauth,
}

public static class SessionRefresh
{
    public const long NearExpiryWindowMs = SessionExpiry.NearExpiryWindowMs;

    public static SessionRefreshAction Decide(
        MusicSession? session,
        bool forceExpired = false,
        long? nowMs = null,
        long windowMs = NearExpiryWindowMs)
    {
        if (session == null)
        {
            return SessionRefreshAction.None;
        }

        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var needsRefresh = forceExpired
            || SessionExpiry.MusicSessionNearExpiry(session.ExpireTime, now, windowMs);
        if (!needsRefresh)
        {
            return SessionRefreshAction.None;
        }

        return HasUsableAccessToken(session.Oauth, now)
            ? SessionRefreshAction.LoginexOnly
            : SessionRefreshAction.SilentReauth;
    }

    public static bool HasUsableAccessToken(MusicOAuth? oauth, long? nowMs = null)
    {
        if (oauth == null
            || string.IsNullOrEmpty(oauth.AccessToken)
            || oauth.AccessExpiresAt is not { } expiresAt)
        {
            return false;
        }

        var now = nowMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return now < expiresAt;
    }
}
