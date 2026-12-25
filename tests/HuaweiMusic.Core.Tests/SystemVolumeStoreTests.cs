namespace HuaweiMusic.Core.Tests;

public sealed class SystemVolumeStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"music-system-volume-{Guid.NewGuid():N}");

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

    private async Task WriteDataAsync(string dataJson)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "system-volume.json"),
            $$"""{"schemaVersion":1,"data":{{dataJson}}}""");
    }

    [Fact]
    public async Task MissingOrMalformedDataLoadsAsNull()
    {
        Assert.Null(await SystemVolumeStore.LoadAsync(_directory));
        foreach (var data in new[] { "{}", "null", """{"volume":"loud"}""", """{"volume":-0.2}""", """{"volume":1.2}""" })
        {
            await WriteDataAsync(data);
            Assert.Null(await SystemVolumeStore.LoadAsync(_directory));
        }

        await File.WriteAllTextAsync(Path.Combine(_directory, "system-volume.json"), "not-json");
        Assert.Null(await SystemVolumeStore.LoadAsync(_directory));
    }

    [Fact]
    public async Task SavedVolumeRoundTripsAndIsClamped()
    {
        await SystemVolumeStore.SaveAsync(_directory, 0.3);
        Assert.Equal(0.3, await SystemVolumeStore.LoadAsync(_directory));

        await SystemVolumeStore.SaveAsync(_directory, 1.8);
        Assert.Equal(1, await SystemVolumeStore.LoadAsync(_directory));
    }
}
