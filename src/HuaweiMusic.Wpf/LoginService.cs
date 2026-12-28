using System.IO;
using System.Text.Json;
using System.Windows;
using HuaweiMusic.Core;

namespace HuaweiMusic.Wpf;

public static class LoginService
{
    public static string ProfileDirectory(string dataDirectory)
    {
        return Path.Combine(dataDirectory, "login-profile");
    }

    public static async Task ClearLoginProfileAsync(string dataDirectory)
    {
        var folder = ProfileDirectory(dataDirectory);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(folder, true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            await Task.Delay(300).ConfigureAwait(false);
        }
    }

    public static async Task<MusicSession> RunAsync(CancellationToken cancellationToken)
    {
        var (code, attempt) = await RunAuthorizeWindowAsync(
            silent: false, silentPromptNone: false, timeout: null, cancellationToken).ConfigureAwait(false);
        return await ExchangeCodeForSessionAsync(code, attempt, fallbackRefreshToken: null, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<MusicSession> RunRefreshAsync(
        MusicSession current, SessionRefreshAction action, CancellationToken cancellationToken)
    {
        AppLog.Write(AppServices.DataDirectory, $"[auth-refresh] start action={action}");
        if (action == SessionRefreshAction.LoginexOnly
            && !string.IsNullOrEmpty(current.Oauth?.AccessToken))
        {
            try
            {
                var deviceId = string.IsNullOrWhiteSpace(current.DeviceId)
                    ? AuthProtocol.CreateDeviceId()
                    : current.DeviceId;
                var music = await AuthProtocol.ExchangeMusicSessionAsync(
                    current.Oauth.AccessToken, cancellationToken: cancellationToken, deviceId: deviceId)
                    .ConfigureAwait(false);
                var profile = current.Profile;
                if (string.IsNullOrWhiteSpace(profile?.Nickname) || string.IsNullOrWhiteSpace(profile?.AvatarUrl))
                {
                    var fetched = await TryFetchProfileAsync(current.Oauth.AccessToken, cancellationToken)
                        .ConfigureAwait(false);
                    profile = AuthProtocol.MergeProfiles(fetched, profile);
                }

                var session = new MusicSession(
                    RequiredString(music, "token"),
                    OptionalString(music, "snsUserID") ?? current.SnsUserID,
                    OptionalString(music, "expireTime"),
                    current.Oauth,
                    deviceId,
                    profile);
                AppLog.Write(
                    AppServices.DataDirectory,
                    $"[auth-refresh] loginex fast-path succeeded expireTime={session.ExpireTime ?? "none"}");
                return session;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                AppLog.Write(
                    AppServices.DataDirectory,
                    $"[auth-refresh] loginex fast-path failed ({error.Message}), falling back to silent reauth");
            }
        }

        var (code, attempt) = await RunAuthorizeWindowAsync(
            silent: true,
            silentPromptNone: false,
            timeout: TimeSpan.FromSeconds(10),
            cancellationToken).ConfigureAwait(false);

        var refreshed = await ExchangeCodeForSessionAsync(
            code, attempt, current.Oauth?.RefreshToken, cancellationToken).ConfigureAwait(false);
        AppLog.Write(
            AppServices.DataDirectory,
            $"[auth-refresh] silent reauth succeeded expireTime={refreshed.ExpireTime ?? "none"}");
        return refreshed;
    }

    private static async Task<(string Code, LoginAttempt Attempt)> RunAuthorizeWindowAsync(
        bool silent,
        bool silentPromptNone,
        TimeSpan? timeout,
        CancellationToken cancellationToken)
    {
        var dispatcher = Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("界面线程不可用。");
        var folder = ProfileDirectory(AppServices.DataDirectory);
        var inner = await dispatcher.InvokeAsync(async () =>
        {
            var window = new LoginWindow(folder, silent, silentPromptNone, timeout);
            try
            {
                window.Show();
                var code = await window.StartAsync(cancellationToken).ConfigureAwait(true);
                return (code, window.Attempt);
            }
            finally
            {
                if (!window.Dispatcher.HasShutdownStarted && !window.Dispatcher.HasShutdownFinished)
                {
                    window.Close();
                }
            }
        });
        return await inner.ConfigureAwait(false);
    }

    private static async Task<MusicSession> ExchangeCodeForSessionAsync(
        string code,
        LoginAttempt attempt,
        string? fallbackRefreshToken,
        CancellationToken cancellationToken)
    {
        var tokens = await AuthProtocol.ExchangeCodeAsync(
            code, attempt, cancellationToken: cancellationToken).ConfigureAwait(false);
        var accessToken = RequiredString(tokens, "access_token");
        var refreshToken = OptionalString(tokens, "refresh_token") ?? fallbackRefreshToken;
        var accessExpiresAt = AuthProtocol.ComputeAccessExpiresAt(tokens);
        var deviceId = AuthProtocol.CreateDeviceId();
        var musicTask = AuthProtocol.ExchangeMusicSessionAsync(
            accessToken, cancellationToken: cancellationToken, deviceId: deviceId);
        var profileTask = TryFetchProfileAsync(accessToken, cancellationToken);
        var music = await musicTask.ConfigureAwait(false);
        var fetchedProfile = await profileTask.ConfigureAwait(false);
        var idTokenProfile = AuthProtocol.TryParseProfileFromIdToken(tokens);
        var profile = AuthProtocol.MergeProfiles(fetchedProfile, idTokenProfile);
        return new MusicSession(
            RequiredString(music, "token"),
            OptionalString(music, "snsUserID"),
            OptionalString(music, "expireTime"),
            string.IsNullOrEmpty(refreshToken)
                ? null
                : new MusicOAuth(refreshToken, accessToken, accessExpiresAt),
            deviceId,
            profile);
    }

    public static async Task<UserProfile?> TryFetchProfileAsync(
        string accessToken, CancellationToken cancellationToken = default)
    {
        try
        {
            return await AuthProtocol.FetchUserProfileAsync(
                accessToken, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            AppLog.Write(AppServices.DataDirectory, $"[auth-profile] fetch failed: {error.Message}");
            return null;
        }
    }

    private static string RequiredString(in JsonElement element, string name)
    {
        return OptionalString(element, name)
            ?? throw new InvalidOperationException("响应缺少必需字段");
    }

    private static string? OptionalString(in JsonElement element, string name)
    {
        return element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }
}
