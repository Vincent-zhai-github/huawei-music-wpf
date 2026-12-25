using System.Text.Json;
using HuaweiMusic.Core;

namespace HuaweiMusic.Core.Tests;

internal sealed record SettingsState(string CloseBehavior);

internal sealed record QueueState(int Index);

internal sealed record FallbackState(bool Fallback);

public sealed class JsonStoreTests
{
    [Fact]
    public async Task RoundTripsSchemaVersionedData()
    {
        var directory = TestPaths.CreateTempDirectory("json-store");
        try
        {
            await JsonStore.SaveAsync(directory, "settings", new SettingsState("tray"));

            using var raw = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "settings.json")));
            Assert.Equal(1, raw.RootElement.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("tray", raw.RootElement.GetProperty("data").GetProperty("closeBehavior").GetString());
            Assert.Equal(new SettingsState("tray"), await JsonStore.LoadAsync<SettingsState>(directory, "settings", null));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task CorruptFileIsBackedUpAndReplacedByFallback()
    {
        var directory = TestPaths.CreateTempDirectory("json-store");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "queue.json"), "{ not json");

            Assert.Null(await JsonStore.LoadAsync<QueueState>(directory, "queue", null));
            Assert.Equal("{ not json", await File.ReadAllTextAsync(Path.Combine(directory, "queue.json.bak")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UnknownSchemaVersionFallsBackInsteadOfTrustingPayload()
    {
        var directory = TestPaths.CreateTempDirectory("json-store");
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(directory, "settings.json"),
                "{\"schemaVersion\":2,\"data\":{\"volume\":1}}");

            Assert.Equal(
                new FallbackState(true),
                await JsonStore.LoadAsync(directory, "settings", new FallbackState(true)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task QueuedWritesFinishInCallOrderAndClearingRemovesBackups()
    {
        var directory = TestPaths.CreateTempDirectory("json-store");
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 20)
                .Select(index => JsonStore.SaveAsync(directory, "queue", new QueueState(index))));
            Assert.Equal(new QueueState(19), await JsonStore.LoadAsync<QueueState>(directory, "queue", null));

            await File.WriteAllTextAsync(Path.Combine(directory, "queue.json.bak"), "private synthetic backup");
            var pending = JsonStore.SaveAsync(directory, "queue", new QueueState(20));
            await JsonStore.ClearAsync(directory, "queue");
            await pending;

            Assert.False(File.Exists(Path.Combine(directory, "queue.json")));
            Assert.False(File.Exists(Path.Combine(directory, "queue.json.bak")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingFileReturnsFallbackWithoutCreatingAnything()
    {
        var directory = TestPaths.CreateTempDirectory("json-store");
        try
        {
            Assert.Null(await JsonStore.LoadAsync<QueueState>(directory, "queue", null));
            Assert.False(File.Exists(Path.Combine(directory, "queue.json")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ClearMissingDirectoryDoesNotThrow()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"hw-missing-{Guid.NewGuid():N}");
        await JsonStore.ClearAsync(missing, "queue");
        Assert.False(Directory.Exists(missing));
    }
}
