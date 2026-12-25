using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class LyricsCacheTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"music-lyrics-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private LyricsCache Cache()
    {
        return new LyricsCache(_root);
    }

    private static LyricsDoc Doc(bool synced = true, string source = "kugou")
    {
        return new LyricsDoc(
            synced,
            new List<LyricLine> { new(synced ? 1000 : null, "第一句", null, null) },
            source,
            "安静",
            "周杰伦");
    }

    [Fact]
    public async Task CachedDocumentsRoundTrip()
    {
        var cache = Cache();
        await cache.WriteCachedAsync("track-1", Doc());
        var cached = await cache.ReadCachedAsync("track-1");
        Assert.NotNull(cached);
        Assert.True(cached.Synced);
        Assert.Equal("kugou", cached.Source);
        Assert.Equal("第一句", cached.Lines[0].Text);
    }

    [Fact]
    public async Task PreKrcCachesAreIgnoredSoWordSegmentsCanBeRefetched()
    {
        var cache = Cache();
        Directory.CreateDirectory(Path.Combine(_root, "lyrics-cache"));
        var path = Path.Combine(_root, "lyrics-cache", $"{LyricsStore.CacheKey("track-1")}.json");
        var savedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 1000;
        await File.WriteAllTextAsync(
            path,
            $$$"""{"version":1,"trackId":"track-1","savedAt":{{{savedAt}}},"doc":{"synced":true,"lines":[{"timeMs":1000,"text":"x"}]}}""");
        Assert.Null(await cache.ReadCachedAsync("track-1"));

        await cache.WriteCachedAsync("track-1", Doc());
        Assert.NotNull(await cache.ReadCachedAsync("track-1"));
    }

    [Fact]
    public async Task EmptyDocumentsAreNeverCached()
    {
        var cache = Cache();
        await cache.WriteCachedAsync("track-1", new LyricsDoc(false, Array.Empty<LyricLine>()));
        Assert.Null(await cache.ReadCachedAsync("track-1"));
        Assert.False(File.Exists(Path.Combine(_root, "lyrics-cache", $"{LyricsStore.CacheKey("track-1")}.json")));
    }

    [Fact]
    public async Task ExpiredOrForeignEntriesAreIgnored()
    {
        var cache = Cache();
        Directory.CreateDirectory(Path.Combine(_root, "lyrics-cache"));
        var path = Path.Combine(_root, "lyrics-cache", $"{LyricsStore.CacheKey("track-1")}.json");
        var savedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (91L * 24 * 60 * 60 * 1000);
        await File.WriteAllTextAsync(path, $$"""{"version":1,"trackId":"track-1","savedAt":{{savedAt}},"doc":null}""");
        Assert.Null(await cache.ReadCachedAsync("track-1"));

        await File.WriteAllTextAsync(
            path,
            """{"version":1,"trackId":"other","savedAt":9999999999999,"doc":{"synced":true,"lines":[{"timeMs":1000,"text":"x"}]}}""");
        Assert.Null(await cache.ReadCachedAsync("track-1"));
    }

    [Fact]
    public async Task LocalImportsWinAndAlwaysReportTheLocalSource()
    {
        var cache = Cache();
        await cache.WriteLocalAsync("track-1", "song.lrc", Doc(source: "kugou"));
        var local = await cache.ReadLocalAsync("track-1");
        Assert.NotNull(local);
        Assert.Equal("local", local.Doc.Source);
        Assert.Equal("song.lrc", local.FileName);
        Assert.True(local.ImportedAt > 0);
        Assert.Null(await cache.ReadLocalAsync("track-2"));
    }

    [Fact]
    public async Task RemoveLocalReportsWhetherAnythingExisted()
    {
        var cache = Cache();
        Assert.False(await cache.RemoveLocalAsync("track-1"));
        await cache.WriteLocalAsync("track-1", "song.lrc", Doc());
        Assert.True(await cache.RemoveLocalAsync("track-1"));
        Assert.Null(await cache.ReadLocalAsync("track-1"));
    }

    [Fact]
    public async Task ReadLyricsFileRejectsJunkWithTheLegacyMessages()
    {
        var cache = Cache();
        Directory.CreateDirectory(_root);
        var missing = Path.Combine(_root, "missing.lrc");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => cache.ReadLyricsFileAsync(missing));
        Assert.Equal("请选择一个歌词文件", error.Message);

        var huge = Path.Combine(_root, "huge.lrc");
        await File.WriteAllBytesAsync(huge, new byte[512 * 1024 + 1]);
        error = await Assert.ThrowsAsync<InvalidOperationException>(() => cache.ReadLyricsFileAsync(huge));
        Assert.Equal("歌词文件过大（上限 512 KB）", error.Message);

        var empty = Path.Combine(_root, "empty.lrc");
        await File.WriteAllTextAsync(empty, "   \n");
        error = await Assert.ThrowsAsync<InvalidOperationException>(() => cache.ReadLyricsFileAsync(empty));
        Assert.Equal("歌词文件是空的", error.Message);
    }

    [Fact]
    public async Task ReadLyricsFileDecodesEncodingsAndKeepsTheFileName()
    {
        var cache = Cache();
        Directory.CreateDirectory(_root);
        var text = "[00:01.00]第一句";
        var unicode = Path.Combine(_root, "unicode.lrc");
        await File.WriteAllBytesAsync(
            unicode, new byte[] { 0xff, 0xfe }.Concat(Encoding.Unicode.GetBytes(text)).ToArray());
        var decoded = await cache.ReadLyricsFileAsync(unicode);
        Assert.Equal(text, decoded.Text);
        Assert.Equal("unicode.lrc", decoded.FileName);

        var gbk = Path.Combine(_root, "gbk.lrc");
        await File.WriteAllBytesAsync(gbk, [0xd6, 0xd0, 0xce, 0xc4]);
        Assert.Equal("中文", (await cache.ReadLyricsFileAsync(gbk)).Text);
    }

    [Fact]
    public async Task InfoAndClearReportTheCacheSize()
    {
        var cache = Cache();
        await cache.WriteCachedAsync("track-1", Doc());
        await cache.WriteLocalAsync("track-1", "song.lrc", Doc());
        var info = await cache.InfoAsync();
        Assert.Equal(1, info.Entries);
        Assert.Equal(1, info.LocalEntries);
        Assert.True(info.Bytes > 0);
        Assert.True(info.LocalBytes > 0);

        var cleared = await cache.ClearAsync(local: true);
        Assert.Equal(0, cleared.Entries);
        Assert.Equal(0, cleared.LocalEntries);
    }

    private static JsonElement Parse(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
