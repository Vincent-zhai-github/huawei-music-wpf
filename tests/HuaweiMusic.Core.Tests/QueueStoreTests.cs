namespace HuaweiMusic.Core.Tests;

public sealed class QueueStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"music-queue-{Guid.NewGuid():N}");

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

    private static Track T(string id) => new() { Id = id, Title = id.ToUpperInvariant(), Artists = [] };

    private static void AssertTracksEqual(Track expected, Track actual)
    {
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Title, actual.Title);
        Assert.Equal(expected.Artists.ToList(), actual.Artists.ToList());
        Assert.Equal(expected.Album, actual.Album);
        Assert.Equal(expected.CoverUrl, actual.CoverUrl);
        Assert.Equal(expected.DurationSeconds, actual.DurationSeconds);
        Assert.Equal(expected.Available, actual.Available);
        Assert.Equal(expected.Qualities?.ToList(), actual.Qualities?.ToList());
    }

    private async Task WriteQueueDataAsync(string dataJson)
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(
            Path.Combine(_directory, "queue.json"),
            $$"""{"schemaVersion":1,"data":{{dataJson}}}""");
    }

    [Fact]
    public async Task MissingOrMalformedQueueLoadsAsNull()
    {
        Assert.Null(await QueueStore.LoadAsync(_directory));
        foreach (var data in new[]
        {
            "null",
            "{}",
            "\"x\"",
            "{\"tracks\":\"x\"}",
            "{\"tracks\":[]}",
            "{\"tracks\":[{\"id\":\"\",\"title\":\"A\"}]}",
            "{\"tracks\":[{\"title\":\"no-id\"}]}",
            "{\"tracks\":[{\"id\":\"a\"}]}",
        })
        {
            await WriteQueueDataAsync(data);
            Assert.Null(await QueueStore.LoadAsync(_directory));
        }

        await File.WriteAllTextAsync(Path.Combine(_directory, "queue.json"), "not-json");
        Assert.Null(await QueueStore.LoadAsync(_directory));
    }

    [Fact]
    public async Task SanitizeDropsInvalidTracksAndClampsIndexAndPosition()
    {
        await WriteQueueDataAsync("""
            {"tracks":[{"id":"","title":"x"},{"title":"no-id"},{"id":"a","title":"A"},{"id":5,"title":"n"},{"id":"b"}],"index":9,"positionSeconds":-4}
            """);
        var loaded = await QueueStore.LoadAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(new[] { "a" }, loaded.Tracks.Select(track => track.Id).ToList());
        Assert.Equal(0, loaded.Index);
        Assert.Equal(0, loaded.PositionSeconds);
        await WriteQueueDataAsync("""
            {"tracks":[{"id":"a","title":"A"}],"index":0,"positionSeconds":3.25}
            """);
        loaded = await QueueStore.LoadAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(3.25, loaded.PositionSeconds);
    }

    [Fact]
    public async Task TrackSanitizationFollowsLegacySemantics()
    {
        var artists = string.Join(
            ",",
            Enumerable.Range(0, 12).Select(index => index == 5
                ? "{\"name\":\"\"}"
                : $$"""{"name":"N{{index}}","id":"i{{index}}"}"""));
        await WriteQueueDataAsync($$"""
            {"tracks":[{"id":"t","title":"T","artists":[{{artists}}],"album":{"id":"al"},"coverUrl":"javascript:alert(1)","durationSeconds":"x","available":false,"qualities":[{"quality":"bogus"},{"quality":"hq","format":"m4a"},{"quality":"standard","format":"mp3","fileSize":100},{"quality":"hq","format":"dup"},{"quality":"lossless","fileSize":-1},{"quality":"ultra"}]},{"id":"{{new string('x', 201)}}","title":"L"},{"id":"u","title":"U","coverUrl":"https://contentmedia.dbankcdn.cn/c.jpg","album":{"id":"al2","title":"AL2"},"durationSeconds":204.5,"qualities":[]}],"index":0,"positionSeconds":0}
            """);
        var loaded = await QueueStore.LoadAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(new[] { "t", "u" }, loaded.Tracks.Select(track => track.Id).ToList());
        var track = loaded.Tracks[0];
        Assert.Equal(10, track.Artists.Count);
        Assert.Equal("N0", track.Artists[0].Name);
        Assert.Equal("i0", track.Artists[0].Id);
        Assert.Null(track.Album);
        Assert.Null(track.CoverUrl);
        Assert.Null(track.DurationSeconds);
        Assert.False(track.Available);
        Assert.NotNull(track.Qualities);
        Assert.Equal(
            new[] { Quality.Standard, Quality.Hq, Quality.Lossless, Quality.Ultra },
            track.Qualities!.Select(info => info.Quality).ToList());
        Assert.Equal("mp3", track.Qualities[0].Format);
        Assert.Equal(100, track.Qualities[0].FileSize);
        Assert.Equal("m4a", track.Qualities[1].Format);
        Assert.Null(track.Qualities[1].FileSize);
        Assert.Null(track.Qualities[2].Format);
        Assert.Null(track.Qualities[2].FileSize);
        var clean = loaded.Tracks[1];
        Assert.Equal("https://contentmedia.dbankcdn.cn/c.jpg", clean.CoverUrl);
        Assert.Equal("AL2", clean.Album!.Title);
        Assert.Equal(204.5, clean.DurationSeconds);
        Assert.True(clean.Available);
        Assert.Null(clean.Qualities);
    }

    [Fact]
    public async Task SaveRoundTripsTheSanitizedQueue()
    {
        var track = new Track
        {
            Id = "t1",
            Title = "Song",
            Artists = [new ArtistRef("a1", "Artist")],
            Album = new AlbumRef("al", "Album"),
            CoverUrl = "https://contentmedia.dbankcdn.cn/c.jpg",
            DurationSeconds = 200.5,
            Available = true,
            Qualities = [new TrackQualityInfo(Quality.Lossless, "flac", 32000000)],
        };
        var saved = new SavedQueue([track, T("b")], 1, 12.5);
        await QueueStore.SaveAsync(_directory, saved);
        var loaded = await QueueStore.LoadAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded.Index);
        Assert.Equal(12.5, loaded.PositionSeconds);
        Assert.Equal(2, loaded.Tracks.Count);
        AssertTracksEqual(saved.Tracks[0], loaded.Tracks[0]);
        AssertTracksEqual(saved.Tracks[1], loaded.Tracks[1]);
        var raw = await File.ReadAllTextAsync(Path.Combine(_directory, "queue.json"));
        Assert.Contains("\"schemaVersion\":1", raw);
        Assert.Contains("\"quality\":\"lossless\"", raw);
        Assert.False(loaded.IsPrivateFm);
    }

    [Fact]
    public async Task PrivateFmFlagRoundTrips()
    {
        await QueueStore.SaveAsync(_directory, new SavedQueue([T("fm1"), T("fm2")], 0, 18.5, IsPrivateFm: true));
        var loaded = await QueueStore.LoadAsync(_directory);
        Assert.NotNull(loaded);
        Assert.True(loaded.IsPrivateFm);
        Assert.Equal(18.5, loaded.PositionSeconds);
    }

    [Fact]
    public async Task QueueTruncatesToTenThousandTracks()
    {
        var tracks = string.Join(
            ",",
            Enumerable.Range(0, 10005).Select(index => $$"""{"id":"t{{index}}","title":"X"}"""));
        await WriteQueueDataAsync($$"""{"tracks":[{{tracks}}],"index":0,"positionSeconds":0}""");
        var loaded = await QueueStore.LoadAsync(_directory);
        Assert.NotNull(loaded);
        Assert.Equal(QueueStore.MaxQueueTracks, loaded.Tracks.Count);
        Assert.Equal("t0", loaded.Tracks[0].Id);
        Assert.Equal("t9999", loaded.Tracks[^1].Id);
    }

    [Fact]
    public async Task SavingAnEmptyQueueClearsTheStoredFile()
    {
        await QueueStore.SaveAsync(_directory, new SavedQueue([T("a")], 0, 0));
        Assert.True(File.Exists(Path.Combine(_directory, "queue.json")));
        await QueueStore.SaveAsync(_directory, new SavedQueue([], 0, 0));
        Assert.False(File.Exists(Path.Combine(_directory, "queue.json")));
        Assert.False(File.Exists(Path.Combine(_directory, "queue.json.bak")));
        await QueueStore.ClearAsync(_directory);
        Assert.False(File.Exists(Path.Combine(_directory, "queue.json")));
    }
}
