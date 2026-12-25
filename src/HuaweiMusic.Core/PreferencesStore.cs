using System.Text.Json;

namespace HuaweiMusic.Core;

public sealed record LyricPreferences(double Offset, IReadOnlyDictionary<string, double> TrackOffsets);

public static class PreferencesStore
{
    public const double OffsetLimit = 10;

    public static LyricPreferences Defaults { get; } = new(0, new Dictionary<string, double>());

    public static async Task<LyricPreferences> LoadAsync(string directory)
    {
        var stored = await JsonStore.LoadAsync<JsonElement?>(directory, "preferences", null).ConfigureAwait(false);
        return Sanitize(stored, Defaults);
    }

    public static Task SaveAsync(string directory, LyricPreferences preferences)
    {
        var sanitized = Sanitize(JsonSerializer.SerializeToElement(preferences, CoreJson.Options), preferences);
        return JsonStore.SaveAsync(directory, "preferences", JsonSerializer.SerializeToElement(sanitized, CoreJson.Options));
    }

    public static LyricPreferences Sanitize(in JsonElement? input, LyricPreferences fallback)
    {
        var offset = fallback.Offset;
        var trackOffsets = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var pair in fallback.TrackOffsets)
        {
            trackOffsets[pair.Key] = CleanOffset(pair.Value);
        }

        if (input is { ValueKind: JsonValueKind.Object } element)
        {
            if (element.TryGetProperty("offset", out var offsetElement)
                && offsetElement.ValueKind == JsonValueKind.Number
                && double.IsFinite(offsetElement.GetDouble()))
            {
                offset = CleanOffset(offsetElement.GetDouble());
            }

            if (element.TryGetProperty("trackOffsets", out var tracksElement)
                && tracksElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var track in tracksElement.EnumerateObject())
                {
                    if (trackOffsets.Count >= 200)
                    {
                        break;
                    }

                    if (track.Value.ValueKind != JsonValueKind.Number || !double.IsFinite(track.Value.GetDouble()))
                    {
                        continue;
                    }

                    trackOffsets[track.Name] = CleanOffset(track.Value.GetDouble());
                }
            }
        }

        return new LyricPreferences(offset, trackOffsets);
    }

    public static double CleanOffset(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0;
        }

        var clamped = Math.Min(OffsetLimit, Math.Max(-OffsetLimit, value));
        return Math.Round(clamped * 10) / 10;
    }
}
