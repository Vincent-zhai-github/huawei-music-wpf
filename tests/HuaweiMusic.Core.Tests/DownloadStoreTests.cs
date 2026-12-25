using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class DownloadStoreTests : IDisposable
{
    private readonly string _directory = TestPaths.CreateTempDirectory("download-store-file");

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

    private static DownloadRecord R(string id, long finishedAt, bool success = true) => new(
        id, $"标题{id}", "艺人甲", Quality.Hq,
        success ? $"C:\\音乐\\{id}.mp3" : null,
        1024, finishedAt, success, success ? null : "网络错误");

    [Fact]
    public async Task SaveAndLoadRoundTripsRecords()
    {
        var records = new List<DownloadRecord> { R("a", 100), R("b", 200, success: false) };
        await DownloadStore.SaveAsync(_directory, records);
        var loaded = await DownloadStore.LoadAsync(_directory);
        Assert.Equal(records, loaded.ToList());
    }

    [Fact]
    public async Task LoadReturnsEmptyWhenNothingUsableIsStored()
    {
        Assert.Empty(await DownloadStore.LoadAsync(_directory));
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "downloads.json"), "not-json");
        Assert.Empty(await DownloadStore.LoadAsync(_directory));
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "downloads.json"),
            """{"schemaVersion":1,"data":{"records":"x"}}""");
        Assert.Empty(await DownloadStore.LoadAsync(_directory));
    }

    [Fact]
    public async Task InvalidEntriesAreDroppedOnLoad()
    {
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "downloads.json"),
            """
            {"schemaVersion":1,"data":{"records":[
                {"trackId":"a","title":"t","artist":"ar","quality":"hq","filePath":"C:\\a.mp3","bytes":3,"finishedAt":123,"success":true},
                {"trackId":"","title":"t","finishedAt":124,"success":true},
                {"trackId":"b","title":"t","artist":"ar","finishedAt":0,"success":true},
                {"trackId":"c","title":"t","artist":"ar","quality":"ultra","bytes":5,"finishedAt":125,"success":false,"error":"boom"}
            ]}}
            """);
        var records = await DownloadStore.LoadAsync(_directory);
        Assert.Equal(2, records.Count);
        Assert.Equal("a", records[0].TrackId);
        Assert.Equal(Quality.Hq, records[0].Quality);
        Assert.Equal("c", records[1].TrackId);
        Assert.Equal(Quality.Lossless, records[1].Quality);
        Assert.False(records[1].Success);
        Assert.Equal("boom", records[1].Error);
        Assert.Null(records[1].FilePath);
    }

    [Fact]
    public async Task SaveTrimsToTheNewestMaxEntriesInChronologicalOrder()
    {
        var records = Enumerable.Range(0, 250)
            .Select(index => R($"t{index}", index + 1))
            .ToList();
        await DownloadStore.SaveAsync(_directory, records);
        var loaded = (await DownloadStore.LoadAsync(_directory)).ToList();
        Assert.Equal(DownloadStore.MaxEntries, loaded.Count);
        Assert.Equal(51, loaded[0].FinishedAt);
        Assert.Equal(250, loaded[^1].FinishedAt);
        Assert.Equal("t50", loaded[0].TrackId);
        Assert.Equal("t249", loaded[^1].TrackId);
    }
}
