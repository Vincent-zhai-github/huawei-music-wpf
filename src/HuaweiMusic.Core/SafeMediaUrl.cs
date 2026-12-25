namespace HuaweiMusic.Core;

public static class SafeMediaUrl
{
    private static readonly string[] AllowedSuffixes = [".dbankcdn.cn", ".tingmall.com", ".kuke.com"];

    public static bool IsSafeResourceUrl(string? value)
    {
        if (value == null || !Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
        {
            return false;
        }

        var host = uri.Host;
        foreach (var suffix in AllowedSuffixes)
        {
            if (host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && host.Length > suffix.Length)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSafeMediaUrl(string? value)
    {
        return IsSafeResourceUrl(value);
    }

    public static string DescribeRejection(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "空地址";
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            return "无效地址格式";
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return $"非 HTTPS 协议（{uri.Scheme}）";
        }

        if (uri.UserInfo.Length > 0 || !uri.IsDefaultPort)
        {
            return "包含认证信息或非默认端口";
        }

        return $"域名未在白名单（{uri.Host}）";
    }
}
