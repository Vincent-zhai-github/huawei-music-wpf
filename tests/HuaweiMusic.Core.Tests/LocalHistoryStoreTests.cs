using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class LocalHistoryStoreTests
{
    private static Track T(string id) => new() { Id = id, Title = id.ToUpperInvariant(), Artists = [] };

    [Fact]
    public async Task RecordAsync_MovesExistingTrackToFront_AndDeduplicates()
    {
        var store = new LocalHistoryStore(TestPaths.CreateTempDirectory("history"));
        await store.RecordAsync(T("a"));
        await store.RecordAsync(T("b"));
        await store.RecordAsync(T("c"));

        var entries = await store.RecordAsync(T("a"));

        Assert.Equal(["a", "c", "b"], entries.Select(track => track.Id).ToList());
    }

    [Fact]
    public async Task RecordAsync_TruncatesAtLimit()
    {
        var store = new LocalHistoryStore(TestPaths.CreateTempDirectory("history"));
        for (var index = 0; index < LocalHistoryStore.Limit + 30; index++)
        {
            await store.RecordAsync(T($"id-{index}"));
        }

        var entries = await store.LoadAsync();

        Assert.Equal(LocalHistoryStore.Limit, entries.Count);
        Assert.Equal($"id-{LocalHistoryStore.Limit + 29}", entries[0].Id);
    }

    [Fact]
    public async Task LoadAsync_PersistsAcrossInstances_AndSkipsInvalidEntries()
    {
        var directory = TestPaths.CreateTempDirectory("history");
        var store = new LocalHistoryStore(directory);
        await store.RecordAsync(T("one"));
        await store.RecordAsync(T("two"));

        var payload = JsonDocument.Parse(
            """[{"id":"fresh","title":"FRESH","artists":[]},{"id":"","title":"no-title","artists":[]}]""");
        await JsonStore.SaveAsync(directory, LocalHistoryStore.StoreName, payload.RootElement.Clone());

        var reloaded = await new LocalHistoryStore(directory).LoadAsync();

        Assert.Equal(["fresh"], reloaded.Select(track => track.Id).ToList());
    }

    [Fact]
    public async Task LoadAsync_RejectsNonArrayPayload()
    {
        var directory = TestPaths.CreateTempDirectory("history");
        var store = new LocalHistoryStore(directory);
        await store.RecordAsync(T("kept"));

        await JsonStore.SaveAsync(directory, LocalHistoryStore.StoreName, JsonSerializer.SerializeToElement(new { id = "x" }));

        var entries = await new LocalHistoryStore(directory).LoadAsync();

        Assert.Empty(entries);
    }

    [Fact]
    public async Task ClearAsync_RemovesPersistedEntries()
    {
        var directory = TestPaths.CreateTempDirectory("history");
        var store = new LocalHistoryStore(directory);
        await store.RecordAsync(T("one"));

        var entries = await store.ClearAsync();

        Assert.Empty(entries);
        Assert.Empty(await new LocalHistoryStore(directory).LoadAsync());
    }
}

public sealed class LibraryCacheTests
{
    [Fact]
    public void TryGet_ReturnsStoredValue()
    {
        var cache = new LibraryCache();
        cache.Set("playlists", new PlaylistList([], true));

        var hit = cache.TryGet<PlaylistList>("playlists");

        Assert.NotNull(hit);
        Assert.True(hit!.Data.Truncated);
    }

    [Fact]
    public void TryGet_ExpiredEntryIsRemoved()
    {
        var cache = new LibraryCache(TimeSpan.FromMilliseconds(1));
        cache.Set("playlists", new PlaylistList([], false));
        Thread.Sleep(20);

        Assert.Null(cache.TryGet<PlaylistList>("playlists"));
        Assert.Null(cache.TryGet<PlaylistList>("playlists"));
    }

    [Fact]
    public void TryGet_TypeMismatchReturnsNull()
    {
        var cache = new LibraryCache();
        cache.Set("key", "text");

        Assert.Null(cache.TryGet<PlaylistList>("key"));
    }

    [Fact]
    public void InvalidatePrefix_RemovesOnlyMatchingKeys()
    {
        var cache = new LibraryCache();
        cache.Set("playlist:owned:1:0:50", "detail");
        cache.Set("playlist:owned:2:0:50", "detail");
        cache.Set("playlists", "listing");

        cache.InvalidatePrefix("playlist:");

        Assert.Null(cache.TryGet<string>("playlist:owned:1:0:50"));
        Assert.Null(cache.TryGet<string>("playlist:owned:2:0:50"));
        Assert.NotNull(cache.TryGet<string>("playlists"));
    }

    [Fact]
    public void Clear_RemovesEverything()
    {
        var cache = new LibraryCache();
        cache.Set("a", "1");
        cache.Set("b", "2");

        cache.Clear();

        Assert.Null(cache.TryGet<string>("a"));
        Assert.Null(cache.TryGet<string>("b"));
    }
}
