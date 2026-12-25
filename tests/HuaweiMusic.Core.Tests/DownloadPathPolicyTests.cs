namespace HuaweiMusic.Core.Tests;

public sealed class DownloadPathPolicyTests
{
    [Theory]
    [InlineData("普通曲名", "普通曲名")]
    [InlineData("bad<>:\"/\\|?*name", "badname")]
    [InlineData("  空格  ", "空格")]
    [InlineData("尾点.", "尾点")]
    [InlineData("con", "_con")]
    [InlineData("LPT3", "_LPT3")]
    public void SanitizeNameStripsInvalidCharactersAndReservedNames(string input, string expected)
    {
        Assert.Equal(expected, DownloadPathPolicy.SanitizeName(input, "回退"));
    }

    [Fact]
    public void SanitizeNameFallsBackWhenEmpty()
    {
        Assert.Equal("回退", DownloadPathPolicy.SanitizeName("", "回退"));
        Assert.Equal("回退", DownloadPathPolicy.SanitizeName(null, "回退"));
        Assert.Equal("回退", DownloadPathPolicy.SanitizeName("///", "回退"));
    }

    [Fact]
    public void SanitizeNameTruncatesLongValues()
    {
        var longName = new string('名', 200);
        var cleaned = DownloadPathPolicy.SanitizeName(longName, "回退");
        Assert.True(cleaned.Length <= 80);
        Assert.StartsWith("名", cleaned, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("flac", null, ".flac")]
    [InlineData(".MP3", null, ".mp3")]
    [InlineData("mp3;evil", null, ".mp3evil")]
    [InlineData(null, "audio/mpeg", ".mp3")]
    [InlineData(null, "audio/flac; charset=binary", ".flac")]
    [InlineData(null, "audio/mp4", ".m4a")]
    [InlineData(null, "application/octet-stream", ".mp3")]
    [InlineData(null, null, ".mp3")]
    [InlineData(null, "audio/x-flac", ".flac")]
    public void ExtensionForPrefersFormatThenContentType(string? format, string? contentType, string expected)
    {
        Assert.Equal(expected, DownloadPathPolicy.ExtensionFor(format, contentType));
    }

    [Fact]
    public void ExtensionForRejectsWeirdFormatsAndFallsBackToContentType()
    {
        Assert.Equal(".mp3", DownloadPathPolicy.ExtensionFor("../evil", "audio/mpeg"));
        Assert.Equal(".mp3", DownloadPathPolicy.ExtensionFor(new string('x', 40), "audio/mpeg"));
        Assert.Equal(".mp3", DownloadPathPolicy.ExtensionFor("", "not-a-media-type"));
    }

    [Fact]
    public void BuildFileNameUsesFirstArtistAndSanitizedTitle()
    {
        var artists = new List<ArtistRef>
        {
            new("a1", "周杰伦"),
            new("a2", "方文山"),
        };
        Assert.Equal("周杰伦 - 晴天.flac", DownloadPathPolicy.BuildFileName("晴天", artists, "flac", "audio/mpeg"));
    }

    [Fact]
    public void BuildFileNameHandlesMissingArtistAndTitle()
    {
        Assert.Equal(
            "未知艺人 - 未知标题.mp3",
            DownloadPathPolicy.BuildFileName("", [], null, null));
        Assert.Equal(
            "未知艺人 - 未知标题.mp3",
            DownloadPathPolicy.BuildFileName("///", [], null, null));
    }

    [Fact]
    public void BuildFileNameSanitizesArtistToo()
    {
        var artists = new List<ArtistRef> { new(null, "bad/artist") };
        Assert.Equal(
            "badartist - 歌.mp3",
            DownloadPathPolicy.BuildFileName("歌", artists, null, null));
    }

    [Fact]
    public void ResolveTargetPathCreatesDirectoryAndReturnsUniqueNames()
    {
        var directory = TestPaths.CreateTempDirectory("download-path");
        try
        {
            var first = DownloadPathPolicy.ResolveTargetPath(directory, "歌.mp3");
            Assert.Equal(Path.Combine(directory, "歌.mp3"), first);
            File.WriteAllText(first, "x");

            var second = DownloadPathPolicy.ResolveTargetPath(directory, "歌.mp3");
            Assert.Equal(Path.Combine(directory, "歌 (2).mp3"), second);
            File.WriteAllText(second, "x");

            var third = DownloadPathPolicy.ResolveTargetPath(directory, "歌.mp3");
            Assert.Equal(Path.Combine(directory, "歌 (3).mp3"), third);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
