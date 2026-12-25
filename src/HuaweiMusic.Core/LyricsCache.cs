using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core;

public sealed class LyricsCache(string rootDirectory)
{
    public const long CacheTtlMs = 90L * 24 * 60 * 60 * 1000;
    public const long MaxFileBytes = 512 * 1024;
    private const int CurrentNetworkVersion = 2;
    private const int MaxFiles = 3000;

    private string CacheDirectory => Path.Combine(rootDirectory, "lyrics-cache");

    private string LocalDirectory => Path.Combine(rootDirectory, "lyrics-local");

    public sealed record CacheInfo(long Bytes, long Entries, long LocalBytes, long LocalEntries);

    public sealed record LocalLyrics(LyricsDoc Doc, string FileName, long ImportedAt);

    private sealed record StoredNetwork(int Version, string TrackId, long SavedAt, LyricsDoc Doc);

    private sealed record StoredLocal(int Version, string TrackId, string FileName, long ImportedAt, LyricsDoc Doc);

    public async Task<LyricsDoc?> ReadCachedAsync(string trackId)
    {
        var stored = await ReadJsonFileAsync(Path.Combine(CacheDirectory, $"{LyricsStore.CacheKey(trackId)}.json"))
            .ConfigureAwait(false);
        if (stored == null || !IsTrackMatched(stored.Value, trackId))
        {
            return null;
        }

        if (!stored.Value.TryGetProperty("version", out var versionElement)
            || versionElement.ValueKind != JsonValueKind.Number
            || !versionElement.TryGetInt32(out var version)
            || version != CurrentNetworkVersion)
        {
            return null;
        }

        if (!stored.Value.TryGetProperty("savedAt", out var savedElement)
            || savedElement.ValueKind != JsonValueKind.Number
            || !savedElement.TryGetInt64(out var savedAt))
        {
            return null;
        }

        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - savedAt > CacheTtlMs)
        {
            return null;
        }

        if (!stored.Value.TryGetProperty("doc", out var docElement))
        {
            return null;
        }

        return LyricsStore.SanitizeLyricsDoc(docElement);
    }

    public async Task WriteCachedAsync(string trackId, LyricsDoc doc)
    {
        if (doc.Lines.Count == 0)
        {
            return;
        }

        var path = Path.Combine(CacheDirectory, $"{LyricsStore.CacheKey(trackId)}.json");
        var payload = JsonSerializer.Serialize(
            new StoredNetwork(CurrentNetworkVersion, trackId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), doc),
            CoreJson.Options);
        if (Encoding.UTF8.GetByteCount(payload) > MaxFileBytes)
        {
            return;
        }

        try
        {
            await WriteAtomicAsync(path, payload).ConfigureAwait(false);
            Prune();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public async Task<LocalLyrics?> ReadLocalAsync(string trackId)
    {
        var stored = await ReadJsonFileAsync(Path.Combine(LocalDirectory, $"{LyricsStore.CacheKey(trackId)}.json"))
            .ConfigureAwait(false);
        if (stored == null || !IsTrackMatched(stored.Value, trackId))
        {
            return null;
        }

        if (!stored.Value.TryGetProperty("doc", out var docElement) || docElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var doc = LyricsStore.SanitizeLyricsDoc(docElement);
        if (doc == null)
        {
            return null;
        }

        var fileName = string.Empty;
        if (stored.Value.TryGetProperty("fileName", out var fileNameElement)
            && fileNameElement.ValueKind == JsonValueKind.String)
        {
            fileName = fileNameElement.GetString() ?? string.Empty;
        }

        long importedAt = 0;
        if (stored.Value.TryGetProperty("importedAt", out var importedElement)
            && importedElement.ValueKind == JsonValueKind.Number
            && importedElement.TryGetInt64(out var importedValue))
        {
            importedAt = importedValue;
        }

        return new LocalLyrics(doc with { Source = "local" }, fileName, importedAt);
    }

    public async Task WriteLocalAsync(string trackId, string fileName, LyricsDoc doc)
    {
        var payload = JsonSerializer.Serialize(
            new StoredLocal(
                1,
                trackId,
                fileName.Length <= 200 ? fileName : fileName[..200],
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                doc with { Source = "local" }),
            CoreJson.Options);
        await WriteAtomicAsync(Path.Combine(LocalDirectory, $"{LyricsStore.CacheKey(trackId)}.json"), payload)
            .ConfigureAwait(false);
    }

    public Task<bool> RemoveLocalAsync(string trackId)
    {
        var path = Path.Combine(LocalDirectory, $"{LyricsStore.CacheKey(trackId)}.json");
        if (!File.Exists(path))
        {
            return Task.FromResult(false);
        }

        File.Delete(path);
        return Task.FromResult(true);
    }

    public async Task<(string Text, string FileName)> ReadLyricsFileAsync(string path)
    {
        var stat = new FileInfo(path);
        if (!stat.Exists)
        {
            throw new InvalidOperationException("请选择一个歌词文件");
        }

        if (stat.Length > MaxFileBytes)
        {
            throw new InvalidOperationException("歌词文件过大（上限 512 KB）");
        }

        var text = LyricsStore.DecodeLyricsFile(await File.ReadAllBytesAsync(path).ConfigureAwait(false)).Trim();
        if (text.Length == 0)
        {
            throw new InvalidOperationException("歌词文件是空的");
        }

        return (text, Path.GetFileName(path));
    }

    public Task<CacheInfo> InfoAsync()
    {
        var cache = DirectoryStats(CacheDirectory);
        var local = DirectoryStats(LocalDirectory);
        return Task.FromResult(new CacheInfo(cache.Bytes, cache.Entries, local.Bytes, local.Entries));
    }

    public async Task<CacheInfo> ClearAsync(bool local = false)
    {
        DeleteDirectory(CacheDirectory);
        if (local)
        {
            DeleteDirectory(LocalDirectory);
        }

        return await InfoAsync().ConfigureAwait(false);
    }

    private static bool IsTrackMatched(in JsonElement stored, string trackId)
    {
        return stored.TryGetProperty("trackId", out var idElement)
            && idElement.ValueKind == JsonValueKind.String
            && idElement.GetString() == trackId;
    }

    private static async Task<JsonElement?> ReadJsonFileAsync(string path)
    {
        try
        {
            var stat = new FileInfo(path);
            if (!stat.Exists || stat.Length > MaxFileBytes * 2)
            {
                return null;
            }

            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path).ConfigureAwait(false));
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static async Task WriteAtomicAsync(string path, string text)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporary = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, text).ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void Prune()
    {
        string[] names;
        try
        {
            names = Directory.GetFiles(CacheDirectory, "*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        if (names.Length <= MaxFiles)
        {
            return;
        }

        var stats = new List<(string Path, long Mtime)>();
        foreach (var name in names)
        {
            try
            {
                stats.Add((name, new DateTimeOffset(new FileInfo(name).LastWriteTimeUtc).ToUnixTimeMilliseconds()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        stats.Sort((a, b) => a.Mtime.CompareTo(b.Mtime));
        foreach (var entry in stats.Take(Math.Max(1, stats.Count - MaxFiles)))
        {
            try
            {
                File.Delete(entry.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static (long Bytes, long Entries) DirectoryStats(string directory)
    {
        string[] names;
        try
        {
            names = Directory.GetFiles(directory, "*.json");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (0, 0);
        }

        long bytes = 0;
        long entries = 0;
        foreach (var name in names)
        {
            try
            {
                var stat = new FileInfo(name);
                if (!stat.Exists)
                {
                    continue;
                }

                bytes += stat.Length;
                entries += 1;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return (bytes, entries);
    }

    private static void DeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }
}
