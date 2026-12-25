namespace HuaweiMusic.Core;

public static class SystemVolumeMemory
{
    public const double Tolerance = 0.005;

    public static bool Equivalent(double live, double? remembered)
    {
        return remembered is { } saved
            && double.IsFinite(live)
            && double.IsFinite(saved)
            && Math.Abs(live - saved) <= Tolerance;
    }

    public static bool NeedsRestore(double? remembered, double live)
    {
        return remembered is { } saved
            && double.IsFinite(saved)
            && saved is >= 0 and <= 1
            && double.IsFinite(live)
            && Math.Abs(live - saved) > Tolerance;
    }

    public static double Sanitize(double volume)
    {
        return double.IsFinite(volume) ? Math.Clamp(volume, 0, 1) : 1;
    }
}
