namespace HuaweiMusic.Core;

public sealed record FrequentArtist(string Name, string? Id, string? CoverUrl, int Plays);

public static class DiscoveryMath
{
    public static IReadOnlyList<FrequentArtist> FrequentArtists(IReadOnlyList<Track>? history, int limit = 8)
    {
        if (history == null || history.Count == 0 || limit <= 0)
        {
            return Array.Empty<FrequentArtist>();
        }

        var order = new List<string>();
        var buckets = new Dictionary<string, FrequentArtist>(StringComparer.Ordinal);
        foreach (var track in history)
        {
            if (track.Artists.Count == 0)
            {
                continue;
            }

            var first = track.Artists[0];
            var name = (first.Name ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                continue;
            }

            var key = string.IsNullOrWhiteSpace(first.Id) ? "name:" + name : "id:" + first.Id;
            if (buckets.TryGetValue(key, out var current))
            {
                buckets[key] = current with
                {
                    Plays = current.Plays + 1,
                    CoverUrl = current.CoverUrl ?? track.CoverUrl,
                };
                continue;
            }

            buckets[key] = new FrequentArtist(name, first.Id, track.CoverUrl, 1);
            order.Add(key);
        }

        return order
            .Select(key => buckets[key])
            .OrderByDescending(artist => artist.Plays)
            .Take(limit)
            .ToArray();
    }

    public static IReadOnlyList<T> PickPicks<T>(IReadOnlyList<T>? tracks, int seed, int size)
    {
        if (tracks == null || tracks.Count == 0 || size <= 0)
        {
            return Array.Empty<T>();
        }

        if (tracks.Count <= size)
        {
            return tracks.ToArray();
        }

        var order = Enumerable.Range(0, tracks.Count).ToList();
        var state = Math.Abs((long)seed) * 9301 + 49297;
        for (var i = order.Count - 1; i > 0; i -= 1)
        {
            state = (state * 9301 + 49297) % 233280;
            var j = (int)(state / 233280.0 * (i + 1));
            (order[i], order[j]) = (order[j], order[i]);
        }

        return order.Take(size).Select(index => tracks[index]).ToArray();
    }

    public static IReadOnlyList<Track> FilterTracks(IReadOnlyList<Track>? tracks, string? query)
    {
        if (tracks == null || tracks.Count == 0)
        {
            return Array.Empty<Track>();
        }

        var needle = (query ?? string.Empty).Trim();
        if (needle.Length == 0)
        {
            return tracks;
        }

        return tracks.Where(track => Matches(track, needle)).ToArray();
    }

    public static Track? ContinueListening(IReadOnlyList<Track>? history, IReadOnlyList<Track>? favorites)
    {
        var pool = new List<Track>();
        if (history != null)
        {
            pool.AddRange(history);
        }

        if (favorites != null)
        {
            pool.AddRange(favorites);
        }

        return pool.FirstOrDefault(track => !string.IsNullOrWhiteSpace(track.CoverUrl))
            ?? pool.FirstOrDefault();
    }

    public static string Greeting(int hour)
    {
        var normalized = ((hour % 24) + 24) % 24;
        return normalized switch
        {
            < 5 => "夜深了",
            < 11 => "早上好",
            < 14 => "中午好",
            < 18 => "下午好",
            _ => "晚上好",
        };
    }

    public static string Greeting(DateTimeOffset now) => Greeting(now.Hour);

    private static bool Matches(Track track, string needle)
    {
        if (track.Title.Contains(needle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (track.Album?.Title?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true)
        {
            return true;
        }

        foreach (var artist in track.Artists)
        {
            if ((artist.Name ?? string.Empty).Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
