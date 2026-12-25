using System.Text.Json;
using HuaweiMusic.Core;
using Xunit;

namespace HuaweiMusic.Core.Tests;

public sealed class UpdateFeedPlannerTests
{
    [Fact]
    public void BuildTargets_WithoutCustomFeed_ReturnsGitHubReleasesOnly()
    {
        var targets = UpdateFeedPlanner.BuildTargets(null);

        var target = Assert.Single(targets);
        Assert.Equal(UpdateSourceKind.GitHubReleases, target.Kind);
        Assert.Equal("https://github.com/Vincent-zhai-github/huawei-music-wpf", target.Location);
    }

    [Fact]
    public void BuildTargets_WithHttpsMirror_PlacesMirrorBeforeGitHubFallback()
    {
        var targets = UpdateFeedPlanner.BuildTargets("https://updates.example.com/huawei-music/");

        Assert.Equal(2, targets.Count);
        Assert.Equal(UpdateSourceKind.CustomWeb, targets[0].Kind);
        Assert.Equal("https://updates.example.com/huawei-music", targets[0].Location);
        Assert.Equal(UpdateSourceKind.GitHubReleases, targets[1].Kind);
    }

    [Fact]
    public void BuildTargets_WithLocalDirectory_SupportsLocalTesting()
    {
        var targets = UpdateFeedPlanner.BuildTargets(@"C:\Temp\VelopackFeed");

        Assert.Equal(2, targets.Count);
        Assert.Equal(UpdateSourceKind.CustomLocalDirectory, targets[0].Kind);
        Assert.Equal(@"C:\Temp\VelopackFeed", targets[0].Location);
        Assert.Equal(UpdateSourceKind.GitHubReleases, targets[1].Kind);
    }

    [Fact]
    public void CleanCustomFeedUrl_RejectsUnsupportedSchemes()
    {
        Assert.Equal(string.Empty, UpdateFeedPlanner.CleanCustomFeedUrl("ftp://example.com/releases"));
        Assert.Equal(string.Empty, UpdateFeedPlanner.CleanCustomFeedUrl("javascript:alert(1)"));
        Assert.False(UpdateFeedPlanner.IsValidCustomFeedUrl("not a url"));
        Assert.True(UpdateFeedPlanner.IsValidCustomFeedUrl(""));
    }

    [Fact]
    public void SettingsStore_SanitizeUpdate_PreservesValidValuesAndCleansInvalidFeed()
    {
        using var doc = JsonDocument.Parse("""{"update":{"autoCheckOnStartup":false,"customFeedUrl":"https://mirror.example.com/feed/"}}""");
        var sanitized = SettingsStore.Sanitize(doc.RootElement, SettingsStore.Defaults);

        Assert.False(sanitized.Update.AutoCheckOnStartup);
        Assert.Equal("https://mirror.example.com/feed", sanitized.Update.CustomFeedUrl);

        using var bad = JsonDocument.Parse("""{"update":{"customFeedUrl":"invalid-scheme://test"}}""");
        var cleaned = SettingsStore.Sanitize(bad.RootElement, SettingsStore.Defaults);
        Assert.Equal(string.Empty, cleaned.Update.CustomFeedUrl);
    }
}
