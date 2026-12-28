using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuaweiMusic.Core;

public sealed record StoredMusicSession(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("music")] StoredMusicCredential Music,
    [property: JsonPropertyName("oauth")] StoredOAuthCredential? OAuth = null,
    [property: JsonPropertyName("profile")] StoredUserProfile? Profile = null);

public sealed record StoredUserProfile(
    [property: JsonPropertyName("nickname")] string? Nickname = null,
    [property: JsonPropertyName("avatarUrl")] string? AvatarUrl = null);

public sealed record StoredMusicCredential(
    [property: JsonPropertyName("token")] string Token,
    [property: JsonPropertyName("snsUserID")] string? SnsUserID = null,
    [property: JsonPropertyName("expireTime")] string? ExpireTime = null,
    [property: JsonPropertyName("deviceId")] string? DeviceId = null);

public sealed record StoredOAuthCredential(
    [property: JsonPropertyName("refreshToken")] string RefreshToken,
    [property: JsonPropertyName("accessToken")] string? AccessToken = null,
    [property: JsonPropertyName("accessExpiresAt")] long? AccessExpiresAt = null);

public static class SessionStore
{
    private const string FileName = "session.enc";

    public static async Task<bool> SaveSessionAsync(string directory, StoredMusicSession session)
    {
        Directory.CreateDirectory(directory);
        var payload = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(session, CoreJson.Options)),
            null,
            DataProtectionScope.CurrentUser);
        var temporary = Path.Combine(
            directory,
            $"session-{RandomNumberGenerator.GetHexString(16)}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await stream.WriteAsync(payload).ConfigureAwait(false);
            }

            File.Move(temporary, Path.Combine(directory, FileName), true);
            return true;
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    public static async Task<StoredMusicSession?> LoadSessionAsync(string directory)
    {
        try
        {
            var bytes = ProtectedData.Unprotect(
                await File.ReadAllBytesAsync(Path.Combine(directory, FileName)).ConfigureAwait(false),
                null,
                DataProtectionScope.CurrentUser);
            using var document = JsonDocument.Parse(bytes);
            return FromJson(document.RootElement);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static Task ClearSessionAsync(string directory)
    {
        try
        {
            File.Delete(Path.Combine(directory, FileName));
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }

        return Task.CompletedTask;
    }

    private static StoredMusicSession? FromJson(in JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.Number
            || version.GetDouble() != 1
            || !root.TryGetProperty("music", out var music)
            || music.ValueKind != JsonValueKind.Object
            || !music.TryGetProperty("token", out var token)
            || token.ValueKind != JsonValueKind.String
            || token.GetString() is not { Length: > 0 } musicToken)
        {
            return null;
        }

        string? snsUserID = music.TryGetProperty("snsUserID", out var sns)
            && sns.ValueKind == JsonValueKind.String
            ? sns.GetString()
            : null;
        string? expireTime = music.TryGetProperty("expireTime", out var expire)
            && expire.ValueKind == JsonValueKind.String
            ? expire.GetString()
            : null;
        string? deviceId = music.TryGetProperty("deviceId", out var dev)
            && dev.ValueKind == JsonValueKind.String
            && dev.GetString() is { Length: > 0 } deviceIdValue
            ? deviceIdValue
            : null;
        StoredOAuthCredential? oauth = null;
        if (root.TryGetProperty("oauth", out var oauthElement)
            && oauthElement.ValueKind == JsonValueKind.Object
            && oauthElement.TryGetProperty("refreshToken", out var refreshToken)
            && refreshToken.ValueKind == JsonValueKind.String
            && refreshToken.GetString() is { Length: > 0 } refreshTokenValue)
        {
            string? accessToken = oauthElement.TryGetProperty("accessToken", out var accessTokenProp)
                && accessTokenProp.ValueKind == JsonValueKind.String
                && accessTokenProp.GetString() is { Length: > 0 } accessTokenValue
                ? accessTokenValue
                : null;
            long? accessExpiresAt = null;
            if (accessToken != null
                && oauthElement.TryGetProperty("accessExpiresAt", out var expiresProp)
                && expiresProp.ValueKind == JsonValueKind.Number
                && expiresProp.TryGetInt64(out var parsedExpires)
                && parsedExpires > 0)
            {
                accessExpiresAt = parsedExpires;
            }

            oauth = new StoredOAuthCredential(refreshTokenValue, accessToken, accessExpiresAt);
        }

        StoredUserProfile? profile = null;
        if (root.TryGetProperty("profile", out var profileElement)
            && profileElement.ValueKind == JsonValueKind.Object)
        {
            string? nickname = profileElement.TryGetProperty("nickname", out var nicknameProp)
                && nicknameProp.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(nicknameProp.GetString())
                ? nicknameProp.GetString()!.Trim()
                : null;
            string? avatarUrl = profileElement.TryGetProperty("avatarUrl", out var avatarProp)
                && avatarProp.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(avatarProp.GetString())
                ? avatarProp.GetString()!.Trim()
                : null;
            if (nickname != null || avatarUrl != null)
            {
                profile = new StoredUserProfile(nickname, avatarUrl);
            }
        }

        return new StoredMusicSession(1, new StoredMusicCredential(musicToken, snsUserID, expireTime, deviceId), oauth, profile);
    }
}
