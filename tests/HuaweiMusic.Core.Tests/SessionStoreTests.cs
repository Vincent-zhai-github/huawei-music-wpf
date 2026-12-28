using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class SessionStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"music-session-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public async Task EncryptsMinimalPayloadAndRestoresIt()
    {
        var candidate = new StoredMusicSession(
            1, new StoredMusicCredential("TEST-ONLY", "TEST-USER"));
        Assert.True(await SessionStore.SaveSessionAsync(_directory, candidate));
        var stored = await File.ReadAllBytesAsync(Path.Combine(_directory, "session.enc"));
        Assert.DoesNotContain("TEST-ONLY", Encoding.UTF8.GetString(stored));
        Assert.Single(Directory.EnumerateFiles(_directory));
        var loaded = await SessionStore.LoadSessionAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(candidate, loaded);
        await SessionStore.ClearSessionAsync(_directory);
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Fact]
    public async Task OAuthRefreshTokenRoundTripsAndIsNormalizedToTheTrustedShape()
    {
        await SessionStore.SaveSessionAsync(
            _directory,
            new StoredMusicSession(1, new StoredMusicCredential("TEST-ONLY"), new StoredOAuthCredential("TEST-RT")));
        var loaded = await SessionStore.LoadSessionAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(new StoredOAuthCredential("TEST-RT"), loaded!.OAuth);
        foreach (var oauthJson in new[]
        {
            "\"x\"", "{}", "{\"refreshToken\":5}", "{\"refreshToken\":\"\"}", "{\"refreshToken\":null}",
        })
        {
            await WriteEncryptedRawAsync($$"""
                {"version":1,"music":{"token":"TEST-ONLY"},"oauth":{{oauthJson}}}
                """);
            var sanitized = await SessionStore.LoadSessionAsync(_directory);
            Assert.NotNull(sanitized);
            Assert.Null(sanitized!.OAuth);
            Assert.Equal(new StoredMusicCredential("TEST-ONLY"), sanitized.Music);
        }
    }

    [Fact]
    public async Task MalformedStoredPayloadsLoadAsNull()
    {
        Assert.Null(await SessionStore.LoadSessionAsync(_directory));
        foreach (var payload in new[]
        {
            "{\"version\":2,\"music\":{\"token\":\"TEST-ONLY\"}}",
            "{\"music\":{\"token\":\"TEST-ONLY\"}}",
            "{\"version\":1,\"music\":{}}",
            "{\"version\":1,\"music\":{\"token\":\"\"}}",
            "{\"version\":1,\"music\":{\"token\":42}}",
            "{\"version\":1}",
            "not-json",
        })
        {
            await WriteEncryptedRawAsync(payload);
            Assert.Null(await SessionStore.LoadSessionAsync(_directory));
        }

        await File.WriteAllBytesAsync(
            Path.Combine(_directory, "session.enc"),
            RandomNumberGenerator.GetBytes(64));
        Assert.Null(await SessionStore.LoadSessionAsync(_directory));
    }

    [Fact]
    public async Task ClearToleratesMissingFileAndSaveOverwritesPreviousSession()
    {
        await SessionStore.ClearSessionAsync(_directory);
        var first = new StoredMusicSession(1, new StoredMusicCredential("FIRST"));
        var second = new StoredMusicSession(1, new StoredMusicCredential("SECOND"));
        Assert.True(await SessionStore.SaveSessionAsync(_directory, first));
        Assert.True(await SessionStore.SaveSessionAsync(_directory, second));
        Assert.Single(Directory.EnumerateFiles(_directory));
        var loaded = await SessionStore.LoadSessionAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal("SECOND", loaded!.Music.Token);
    }

    [Fact]
    public async Task OAuthAccessTokenAndExpiryRoundTripAndRemainBackwardCompatible()
    {
        var full = new StoredMusicSession(
            1,
            new StoredMusicCredential("TEST-ONLY", "USER-1", "20270101000000"),
            new StoredOAuthCredential("TEST-RT", "TEST-AT", 1_700_003_540_000));
        Assert.True(await SessionStore.SaveSessionAsync(_directory, full));
        var loaded = await SessionStore.LoadSessionAsync(_directory);
        Assert.Equal(full, loaded);

        await WriteEncryptedRawAsync("""
            {"version":1,"music":{"token":"LEGACY"},"oauth":{"refreshToken":"LEGACY-RT"}}
            """);
        var legacy = await SessionStore.LoadSessionAsync(_directory);
        Assert.NotNull(legacy);
        Assert.Equal(new StoredOAuthCredential("LEGACY-RT", null, null), legacy!.OAuth);

        await WriteEncryptedRawAsync("""
            {"version":1,"music":{"token":"BAD-EXP"},"oauth":{"refreshToken":"RT","accessToken":"AT","accessExpiresAt":-5}}
            """);
        var sanitized = await SessionStore.LoadSessionAsync(_directory);
        Assert.NotNull(sanitized);
        Assert.Equal(new StoredOAuthCredential("RT", "AT", null), sanitized!.OAuth);
    }

    [Fact]
    public async Task UserProfileRoundTripsAndNormalizesBlankValues()
    {
        var withProfile = new StoredMusicSession(
            1,
            new StoredMusicCredential("TEST-ONLY", "USER-1", "20270101000000"),
            new StoredOAuthCredential("TEST-RT"),
            new StoredUserProfile("测试用户", "https://example.com/avatar.jpg"));
        Assert.True(await SessionStore.SaveSessionAsync(_directory, withProfile));
        var loaded = await SessionStore.LoadSessionAsync(_directory);
        Assert.Equal(withProfile, loaded);

        await WriteEncryptedRawAsync("""
            {"version":1,"music":{"token":"BLANK-PROFILE"},"profile":{"nickname":"  ","avatarUrl":""}}
            """);
        var normalized = await SessionStore.LoadSessionAsync(_directory);
        Assert.NotNull(normalized);
        Assert.Null(normalized!.Profile);
    }

    private async Task WriteEncryptedRawAsync(string json)
    {
        Directory.CreateDirectory(_directory);
        var payload = ProtectedData.Protect(
            Encoding.UTF8.GetBytes(json), null, DataProtectionScope.CurrentUser);
        await File.WriteAllBytesAsync(Path.Combine(_directory, "session.enc"), payload);
    }
}
