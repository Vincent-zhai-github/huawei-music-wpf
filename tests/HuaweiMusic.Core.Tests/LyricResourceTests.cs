using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class LyricResourceTests
{
    private static JsonElement Json(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public void LyricAddressesMustComeFromTheHuaweiCdnAllowlist()
    {
        Assert.Equal(
            "https://cdn.dbankcdn.cn/lrc/1.lrc",
            LyricResource.LyricAddressFrom(Json("""{"lyricAddress":"https://cdn.dbankcdn.cn/lrc/1.lrc"}""")));
        Assert.Equal(
            "https://cdn.tingmall.com/lrc/1.lrc",
            LyricResource.LyricAddressFrom(Json("""{"lyricAddres":"https://cdn.tingmall.com/lrc/1.lrc"}""")));
        Assert.Equal(
            "https://cdn.kuke.com/a.lrc",
            LyricResource.LyricAddressFrom(
                Json($$"""{"contentExInfo":{{JsonSerializer.Serialize(new { lyricAddress = "https://cdn.kuke.com/a.lrc" })}}}""")));
        Assert.Equal(
            "https://cdn.dbankcdn.cn/b.lrc",
            LyricResource.LyricAddressFrom(
                Json("""{"contentExInfo":{"lyrics":{"lineByLineLyric":"https://cdn.dbankcdn.cn/b.lrc"}}}""")));
    }

    [Fact]
    public void SongInfoNestedJsonLyricsExposeBothLineAndWordByWordAddresses()
    {
        var lyricsJson = JsonSerializer.Serialize(new
        {
            lineByLineLyric = "https://music-pics-drcn.dbankcdn.cn/a/b.lrc",
            wordByWordLyric = "https://music-pics-drcn.dbankcdn.cn/a/b.hmrc",
        });
        var payload = Json(JsonSerializer.Serialize(new { songInfo = new { lyrics = lyricsJson } }));

        Assert.Equal("https://music-pics-drcn.dbankcdn.cn/a/b.lrc", LyricResource.LyricAddressFrom(payload));
        Assert.Equal("https://music-pics-drcn.dbankcdn.cn/a/b.hmrc", LyricResource.WordByWordLyricAddressFrom(payload));
        Assert.Null(LyricResource.InlineLyricsFrom(payload));

        var withDirectAddress = Json("""{"songInfo":{"lyricAddress":"https://lyric.tingmall.com/lyric/1.lrc"}}""");
        Assert.Equal("https://lyric.tingmall.com/lyric/1.lrc", LyricResource.LyricAddressFrom(withDirectAddress));

        var unsafeWord = JsonSerializer.Serialize(new { wordByWordLyric = "http://evil.test/a.hmrc" });
        Assert.Null(LyricResource.WordByWordLyricAddressFrom(
            Json(JsonSerializer.Serialize(new { songInfo = new { lyrics = unsafeWord } }))));
    }

    [Theory]
    [InlineData("http://cdn.dbankcdn.cn/lrc/1.lrc")]
    [InlineData("https://dbankcdn.cn/lrc/1.lrc.evil.test/a.lrc")]
    [InlineData("https://user:pass@cdn.dbankcdn.cn/a.lrc")]
    [InlineData("https://cdn.dbankcdn.cn:8443/a.lrc")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("")]
    public void UnsafeOrMalformedLyricAddressesAreRejected(string value)
    {
        Assert.Null(LyricResource.LyricAddressFrom(
            Json($$"""{"lyricAddress":{{JsonSerializer.Serialize(value)}}}""")));
    }

    [Fact]
    public void NullLyricAddressesAreRejected()
    {
        Assert.Null(LyricResource.LyricAddressFrom(Json("""{"lyricAddress":null}""")));
        Assert.Null(LyricResource.LyricAddressFrom(Json("{}")));
    }

    [Fact]
    public void InlineLyricsAreReadFromBothPlainAndWrappedResponseShapes()
    {
        Assert.Equal("[00:01.00]正文", LyricResource.InlineLyricsFrom(Json("""{"lyrics":"[00:01.00]正文"}""")));
        Assert.Equal(
            "第一行\n第二行",
            LyricResource.InlineLyricsFrom(Json("""{"contentExInfo":{"lyrics":"第一行\n第二行"}}""")));
        Assert.Equal(
            "[00:02.00]嵌套",
            LyricResource.InlineLyricsFrom(
                Json($$"""{"contentExInfo":{{JsonSerializer.Serialize(new { Lyrics = "[00:02.00]嵌套" })}}}""")));
    }

    [Fact]
    public void AJsonBlobNestedInTheLyricFieldIsUnwrapped()
    {
        Assert.Equal(
            "[00:03.00]解包",
            LyricResource.InlineLyricsFrom(Json($$"""{"lyrics":{{JsonSerializer.Serialize("{\"lyric\":\"[00:03.00]解包\"}")}}}""")));
        Assert.Null(LyricResource.InlineLyricsFrom(Json("""{"lyrics":"{\"unrelated\":true}"}""")));
        Assert.Null(LyricResource.InlineLyricsFrom(Json("""{"lyrics":"{not json"}""")));
    }

    [Fact]
    public void EmptyOversizedAndNonStringLyricPayloadsAreIgnored()
    {
        Assert.Null(LyricResource.InlineLyricsFrom(Json("""{"lyrics":"   "}""")));
        Assert.Null(LyricResource.InlineLyricsFrom(Json("""{"lyrics":42}""")));
        Assert.Null(LyricResource.InlineLyricsFrom(Json("{}")));
        Assert.Null(LyricResource.InlineLyricsFrom(
            Json($$"""{"lyrics":"{{new string('x', 512 * 1024 + 1)}}"}""")));
    }
}
