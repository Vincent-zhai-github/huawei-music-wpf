namespace HuaweiMusic.Core.Tests;

public sealed class SafeMediaUrlTests
{
    [Fact]
    public void MediaUrlAcceptsHttpsOnKnownHuaweiMusicCdns()
    {
        Assert.True(SafeMediaUrl.IsSafeMediaUrl("https://audio.dbankcdn.cn/path/song.flac?token=x"));
        Assert.True(SafeMediaUrl.IsSafeMediaUrl("https://AUDIO.DBANKCDN.CN/path/song.flac"));
        Assert.True(SafeMediaUrl.IsSafeMediaUrl("https://lyric.tingmall.com/path/song.lrc"));
        Assert.True(SafeMediaUrl.IsSafeMediaUrl("https://image.kuke.com/cover.jpg"));
    }

    [Fact]
    public void MediaUrlDescribeRejectionDoesNotLeakQueryTokens()
    {
        var unknownDomain = SafeMediaUrl.DescribeRejection("https://other.example.com/song.mp3?secret=12345");
        Assert.Contains("other.example.com", unknownDomain);
        Assert.DoesNotContain("secret", unknownDomain);
        Assert.Contains("HTTP", SafeMediaUrl.DescribeRejection("http://audio.dbankcdn.cn/song.mp3"));
        Assert.Equal("空地址", SafeMediaUrl.DescribeRejection(" "));
    }

    [Fact]
    public void MediaUrlRejectsHttpCredentialsPortsAndLookalikeSuffixes()
    {
        string[] rejected =
        [
            "http://audio.dbankcdn.cn/song.mp3",
            "https://user:pass@audio.dbankcdn.cn/song.mp3",
            "https://audio.dbankcdn.cn:8443/song.mp3",
            "https://dbankcdn.cn.evil.example/song.mp3",
            "https://notdbankcdn.cn/song.mp3",
            "file:///tmp/song.mp3",
            "javascript:alert(1)",
            "https://127.0.0.1/song.mp3",
        ];
        foreach (var value in rejected)
        {
            Assert.False(SafeMediaUrl.IsSafeMediaUrl(value), value);
        }
    }
}
