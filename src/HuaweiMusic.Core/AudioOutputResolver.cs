namespace HuaweiMusic.Core;

public readonly record struct AudioOutputDecision(string? EffectiveDeviceId, bool ClearSavedDevice)
{
    public bool FollowSystemDefault => EffectiveDeviceId == null;
}

public static class AudioOutputResolver
{
    private const string MmDevApiPrefix = "#MMDEVAPI#";

    public static AudioOutputDecision Resolve(string? savedDeviceId, IReadOnlyCollection<string> activeDeviceIds)
    {
        if (string.IsNullOrWhiteSpace(savedDeviceId))
        {
            return new AudioOutputDecision(null, false);
        }

        foreach (var activeId in activeDeviceIds)
        {
            if (string.Equals(activeId, savedDeviceId, StringComparison.Ordinal))
            {
                return new AudioOutputDecision(savedDeviceId, false);
            }
        }

        return new AudioOutputDecision(null, true);
    }

    public static string? EndpointIdOf(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return null;
        }

        var marker = deviceId.IndexOf(MmDevApiPrefix, StringComparison.OrdinalIgnoreCase);
        if (marker < 0)
        {
            return deviceId;
        }

        var start = marker + MmDevApiPrefix.Length;
        var end = deviceId.IndexOf('#', start);
        var extracted = end >= 0 ? deviceId[start..end] : deviceId[start..];
        return extracted.Length > 0 ? extracted : deviceId;
    }
}
