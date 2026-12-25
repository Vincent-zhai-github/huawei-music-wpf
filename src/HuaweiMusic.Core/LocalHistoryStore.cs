using System.Text.Json;

namespace HuaweiMusic.Core;

public sealed class LocalHistoryStore
{
    public const int Limit = 200;
    public const string StoreName = "local-history";

    private readonly string _directory;
    private readonly object _sync = new();
    private IReadOnlyList<Track> _entries = Array.Empty<Track>();
    private bool _loaded;

    public LocalHistoryStore(string directory)
    {
        _directory = directory;
    }

    public async Task<IReadOnlyList<Track>> LoadAsync()
    {
        lock (_sync)
        {
            if (_loaded)
            {
                return _entries;
            }
        }

        var stored = await JsonStore
            .LoadAsync<JsonElement?>(_directory, StoreName, null)
            .ConfigureAwait(false);
        var entries = Sanitize(stored);
        lock (_sync)
        {
            _loaded = true;
            _entries = entries;
            return _entries;
        }
    }

    public async Task<IReadOnlyList<Track>> RecordAsync(Track track)
    {
        IReadOnlyList<Track> next;
        lock (_sync)
        {
            next = RecordInto(_entries, track);
            _loaded = true;
            _entries = next;
        }

        await SaveQuietlyAsync(next).ConfigureAwait(false);
        return next;
    }

    public async Task<IReadOnlyList<Track>> ClearAsync()
    {
        lock (_sync)
        {
            _loaded = true;
            _entries = Array.Empty<Track>();
        }

        try
        {
            await JsonStore.ClearAsync(_directory, StoreName).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return Array.Empty<Track>();
    }

    private async Task SaveQuietlyAsync(IReadOnlyList<Track> entries)
    {
        try
        {
            await JsonStore.SaveAsync(
                _directory,
                StoreName,
                JsonSerializer.SerializeToElement(entries, CoreJson.Options)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static IReadOnlyList<Track> Sanitize(JsonElement? stored)
    {
        var entries = new List<Track>();
        if (!stored.HasValue || stored.Value.ValueKind != JsonValueKind.Array)
        {
            return entries;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in stored.Value.EnumerateArray())
        {
            var track = QueueStore.SanitizeTrack(item);
            if (track == null || !seen.Add(track.Id))
            {
                continue;
            }

            entries.Add(track);
            if (entries.Count >= Limit)
            {
                break;
            }
        }

        return entries;
    }

    internal static IReadOnlyList<Track> RecordInto(IReadOnlyList<Track> previous, Track track)
    {
        var next = new List<Track>(Math.Min(previous.Count + 1, Limit)) { track };
        foreach (var entry in previous)
        {
            if (entry.Id != track.Id)
            {
                next.Add(entry);
            }

            if (next.Count >= Limit)
            {
                break;
            }
        }

        return next;
    }
}
