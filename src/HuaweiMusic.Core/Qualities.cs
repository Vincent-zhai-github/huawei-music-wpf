namespace HuaweiMusic.Core;

public static class Qualities
{
    public static readonly Quality[] Order = [Quality.Standard, Quality.Hq, Quality.Lossless, Quality.HiRes];

    private static readonly Dictionary<Quality, string> Codes = new()
    {
        [Quality.Standard] = "1",
        [Quality.Hq] = "2",
        [Quality.Lossless] = "3",
        [Quality.HiRes] = "5",
        [Quality.Ultra] = "7",
    };

    private static readonly Dictionary<Quality, string> Labels = new()
    {
        [Quality.Standard] = "标准",
        [Quality.Hq] = "HQ",
        [Quality.Lossless] = "无损",
        [Quality.HiRes] = "Hi-Res",
        [Quality.Ultra] = "超清",
    };

    public static string? QualityCodeOf(Quality quality)
    {
        return Codes.TryGetValue(quality, out var code) ? code : null;
    }

    public static string LabelOf(Quality quality)
    {
        return Labels[quality];
    }

    public static Quality? QualityFromCode(string? code)
    {
        if (code == null)
        {
            return null;
        }

        if (code == "6")
        {
            return Quality.HiRes;
        }

        foreach (var (quality, value) in Codes)
        {
            if (value == code)
            {
                return quality;
            }
        }

        return null;
    }

    public static Quality? FallbackQuality(Quality? requested, IReadOnlyList<Quality>? available)
    {
        if (available == null || available.Count == 0)
        {
            return null;
        }

        var requestedIndex = requested == null ? -1 : Array.IndexOf(Order, requested.Value);
        var capped = requested == Quality.Ultra
            ? Order.Length - 1
            : requestedIndex < 0 ? 0 : requestedIndex;
        for (var index = capped; index >= 0; index--)
        {
            if (available.Contains(Order[index]))
            {
                return Order[index];
            }
        }

        for (var index = capped + 1; index < Order.Length; index++)
        {
            if (available.Contains(Order[index]))
            {
                return Order[index];
            }
        }

        return null;
    }

    public static Quality? LowerQuality(Quality current, IReadOnlyList<Quality>? available = null)
    {
        var start = current switch
        {
            Quality.Ultra => Order.Length - 1,
            Quality.HiRes => 2,
            Quality.Lossless => 1,
            Quality.Hq => 0,
            _ => -1,
        };
        if (start < 0)
        {
            return null;
        }

        if (available == null || available.Count == 0)
        {
            return Order[start];
        }

        for (var index = start; index >= 0; index--)
        {
            if (available.Contains(Order[index]))
            {
                return Order[index];
            }
        }

        return null;
    }
}
