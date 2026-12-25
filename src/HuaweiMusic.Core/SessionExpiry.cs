using System.Globalization;

namespace HuaweiMusic.Core;

public static class SessionExpiry
{
    public static long? MusicExpiryBound(string? value)
    {
        if (value == null || value.Length != 14)
        {
            return null;
        }

        foreach (var character in value)
        {
            if (character is < '0' or > '9')
            {
                return null;
            }
        }

        var year = int.Parse(value[..4], CultureInfo.InvariantCulture);
        var month = int.Parse(value.Substring(4, 2), CultureInfo.InvariantCulture);
        var day = int.Parse(value.Substring(6, 2), CultureInfo.InvariantCulture);
        var hour = int.Parse(value.Substring(8, 2), CultureInfo.InvariantCulture);
        var minute = int.Parse(value.Substring(10, 2), CultureInfo.InvariantCulture);
        var second = int.Parse(value.Substring(12, 2), CultureInfo.InvariantCulture);
        if (year < 100
            || month is < 1 or > 12
            || day < 1
            || day > DateTime.DaysInMonth(year, month)
            || hour > 23
            || minute > 59
            || second > 59)
        {
            return null;
        }

        var utc = new DateTimeOffset(year, month, day, hour, minute, second, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var local = new DateTimeOffset(year, month, day, hour, minute, second, TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow))
            .ToUnixTimeMilliseconds();
        return Math.Max(utc, local);
    }

    public const long NearExpiryWindowMs = 24L * 3600_000;

    public static bool MusicSessionExpired(string? value, long? nowMs = null)
    {
        var bound = MusicExpiryBound(value);
        return bound != null && (nowMs ?? DateTimeOffset.Now.ToUnixTimeMilliseconds()) > bound.Value;
    }

    public static bool MusicSessionNearExpiry(string? value, long? nowMs = null, long windowMs = NearExpiryWindowMs)
    {
        var bound = MusicExpiryBound(value);
        return bound != null && (nowMs ?? DateTimeOffset.Now.ToUnixTimeMilliseconds()) >= bound.Value - windowMs;
    }
}
