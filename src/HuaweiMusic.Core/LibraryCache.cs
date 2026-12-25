namespace HuaweiMusic.Core;

public sealed record LibraryCacheHit<T>(T Data, long SavedAtTicks);

public sealed class LibraryCache
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(5);

    private readonly TimeSpan _ttl;
    private readonly object _sync = new();
    private readonly Dictionary<string, (object Data, long SavedAtTicks)> _entries = new(StringComparer.Ordinal);

    public LibraryCache(TimeSpan? ttl = null)
    {
        _ttl = ttl ?? DefaultTtl;
    }

    public LibraryCacheHit<T>? TryGet<T>(string key)
    {
        lock (_sync)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.Data is not T typed)
            {
                return null;
            }

            var elapsedTicks = DateTime.UtcNow.Ticks - entry.SavedAtTicks;
            if (elapsedTicks > _ttl.Ticks)
            {
                _entries.Remove(key);
                return null;
            }

            return new LibraryCacheHit<T>(typed, entry.SavedAtTicks);
        }
    }

    public void Set<T>(string key, T data)
    {
        lock (_sync)
        {
            _entries[key] = (data!, DateTime.UtcNow.Ticks);
        }
    }

    public void InvalidatePrefix(string prefix)
    {
        lock (_sync)
        {
            var keys = new List<string>();
            foreach (var key in _entries.Keys)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    keys.Add(key);
                }
            }

            foreach (var key in keys)
            {
                _entries.Remove(key);
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }
}
