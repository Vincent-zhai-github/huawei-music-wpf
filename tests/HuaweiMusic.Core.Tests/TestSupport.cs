namespace HuaweiMusic.Core.Tests;

internal sealed record TestTrack(string Id, string Title);

internal static class TestPaths
{
    public static string CreateTempDirectory(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), $"{prefix}-{Path.GetRandomFileName()}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
