using System.Globalization;

namespace HuaweiMusic.Core;

public static class UiFormat
{
    public static string FormatBytes(double bytes)
    {
        if (!double.IsFinite(bytes) || bytes <= 0)
        {
            return "0 B";
        }

        if (bytes < 1024)
        {
            return $"{Math.Round(bytes).ToString("0", CultureInfo.InvariantCulture)} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{(bytes / 1024).ToString("0.0", CultureInfo.InvariantCulture)} KB";
        }

        return $"{(bytes / (1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} MB";
    }
}
