namespace HuaweiMusic.Core;

public enum UpdateSourceKind
{
    CustomWeb,
    CustomLocalDirectory,
    GitHubReleases,
}

public sealed record UpdateFeedTarget(
    UpdateSourceKind Kind,
    string Location,
    string Label);

public static class UpdateFeedPlanner
{
    public const string DefaultGitHubRepoUrl = "https://github.com/Vincent-zhai-github/huawei-music-wpf";
    public const string DefaultReleasesPageUrl = "https://github.com/Vincent-zhai-github/huawei-music-wpf/releases";
    public const int MaxFeedUrlLength = 500;

    public static string CleanCustomFeedUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var cleaned = new string(raw.Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        if (cleaned.Length == 0 || cleaned.Length > MaxFeedUrlLength)
        {
            return string.Empty;
        }

        if (TryClassifyCustomFeed(cleaned, out _, out var normalized))
        {
            return normalized;
        }

        return string.Empty;
    }

    public static bool IsValidCustomFeedUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        return CleanCustomFeedUrl(raw).Length > 0;
    }

    public static IReadOnlyList<UpdateFeedTarget> BuildTargets(
        string? customFeedUrl,
        string? gitHubRepoUrl = null)
    {
        var targets = new List<UpdateFeedTarget>(2);
        var cleanedCustom = CleanCustomFeedUrl(customFeedUrl);
        if (cleanedCustom.Length > 0
            && TryClassifyCustomFeed(cleanedCustom, out var kind, out var normalized))
        {
            var label = kind == UpdateSourceKind.CustomLocalDirectory ? "本地更新目录" : "自定义更新源";
            targets.Add(new UpdateFeedTarget(kind, normalized, label));
        }

        var repo = string.IsNullOrWhiteSpace(gitHubRepoUrl)
            ? DefaultGitHubRepoUrl
            : gitHubRepoUrl.Trim().TrimEnd('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo[..^4];
        }

        targets.Add(new UpdateFeedTarget(UpdateSourceKind.GitHubReleases, repo, "GitHub Releases"));
        return targets;
    }

    private static bool TryClassifyCustomFeed(string value, out UpdateSourceKind kind, out string normalized)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            {
                kind = UpdateSourceKind.CustomWeb;
                normalized = value.TrimEnd('/');
                return true;
            }

            if (uri.IsFile && !string.IsNullOrWhiteSpace(uri.LocalPath))
            {
                kind = UpdateSourceKind.CustomLocalDirectory;
                normalized = uri.LocalPath;
                return true;
            }
        }

        if (Path.IsPathRooted(value) && value.IndexOfAny(Path.GetInvalidPathChars()) < 0)
        {
            kind = UpdateSourceKind.CustomLocalDirectory;
            normalized = value;
            return true;
        }

        kind = default;
        normalized = string.Empty;
        return false;
    }
}
