using System.Text.Json;

namespace HuaweiMusic.Core;

public sealed record SavedSystemVolume(double Volume);

public static class SystemVolumeStore
{
    private const string Name = "system-volume";

    public static async Task<double?> LoadAsync(string directory)
    {
        var stored = await JsonStore.LoadAsync<JsonElement?>(directory, Name, null).ConfigureAwait(false);
        if (stored is not { } root || root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!root.TryGetProperty("volume", out var element) || element.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        var volume = element.GetDouble();
        return double.IsFinite(volume) && volume is >= 0 and <= 1 ? volume : null;
    }

    public static Task SaveAsync(string directory, double volume)
    {
        return JsonStore.SaveAsync(directory, Name, new SavedSystemVolume(SystemVolumeMemory.Sanitize(volume)));
    }
}
