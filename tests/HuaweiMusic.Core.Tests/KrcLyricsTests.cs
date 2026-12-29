using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core.Tests;

public sealed class KrcLyricsTests
{
    private static readonly byte[] Key =
    [
        0x40, 0x47, 0x61, 0x77, 0x5e, 0x32, 0x74, 0x47,
        0x51, 0x36, 0x31, 0x2d, 0xce, 0xd2, 0x6e, 0x69,
    ];

    private static byte[] Encode(string text)
    {
        using var output = new MemoryStream();
        output.Write("krc1"u8);
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            zlib.Write(bytes, 0, bytes.Length);
        }

        var payload = output.ToArray();
        for (var index = 4; index < payload.Length; index++)
        {
            payload[index] ^= Key[(index - 4) % Key.Length];
        }

        return payload;
    }

    [Fact]
    public void EncryptedZlibContainersRoundTripToTheirPlainText()
    {
        const string text = "[1000,2000]<0,500,0>第一<500,500,0>句";
        var encoded = Encode(text);
        Assert.True(KrcDecoder.LooksLikeKrc(encoded));
        Assert.Equal(text, KrcDecoder.Decode(encoded));
    }

    [Fact]
    public void PlainLrcTextIsNeverTreatedAsKrc()
    {
        var plain = Encoding.UTF8.GetBytes("[00:01.00]第一句");
        Assert.False(KrcDecoder.LooksLikeKrc(plain));
        Assert.Null(KrcDecoder.Decode(plain));
    }

    [Fact]
    public void WordMarksBecomeAbsoluteSegmentTimes()
    {
        var doc = KrcParser.Parse(
            """
            [id:$00000000]
            [ar:测试歌手]
            [ti:测试歌]
            [offset:0]
            [1000,2000]<0,500,0>第一<500,500,0>句
            [3000,2000]<0,800,0>第二句
            """);

        Assert.True(doc.Synced);
        Assert.Equal(2, doc.Lines.Count);
        Assert.Equal(1000, doc.Lines[0].TimeMs);
        Assert.Equal(2000, doc.Lines[0].DurationMs);
        Assert.Equal("第一句", doc.Lines[0].Text);
        Assert.NotNull(doc.Lines[0].Segments);
        Assert.Equal(2, doc.Lines[0].Segments!.Count);
        Assert.Equal(1000, doc.Lines[0].Segments![0].TimeMs);
        Assert.Equal(500, doc.Lines[0].Segments![0].DurationMs);
        Assert.Equal("第一", doc.Lines[0].Segments![0].Text);
        Assert.Equal(1500, doc.Lines[0].Segments![1].TimeMs);
        Assert.Equal(500, doc.Lines[0].Segments![1].DurationMs);
        Assert.Equal("句", doc.Lines[0].Segments![1].Text);
        Assert.Equal(3000, doc.Lines[1].TimeMs);
        Assert.Equal(2000, doc.Lines[1].DurationMs);
        Assert.Equal("第二句", doc.Lines[1].Text);
        Assert.Single(doc.Lines[1].Segments!);
        Assert.Equal(800, doc.Lines[1].Segments![0].DurationMs);
    }

    [Fact]
    public void RowsWithoutWordMarksKeepTheirTextButNoSegments()
    {
        var doc = KrcParser.Parse("[2000,1500]纯行级歌词");
        Assert.True(doc.Synced);
        Assert.Equal("纯行级歌词", Assert.Single(doc.Lines).Text);
        Assert.Null(doc.Lines[0].Segments);
    }

    [Fact]
    public void GlobalOffsetMovesBothLinesAndSegments()
    {
        var doc = KrcParser.Parse(
            """
            [offset:-200]
            [2000,1000]<0,400,0>拖<400,600,0>后
            """);
        Assert.Equal(1800, Assert.Single(doc.Lines).TimeMs);
        Assert.Equal(1800, doc.Lines[0].Segments![0].TimeMs);
        Assert.Equal(2200, doc.Lines[0].Segments![1].TimeMs);
    }

    [Fact]
    public void DuplicateTimedRowsCollapseIntoTranslations()
    {
        var doc = KrcParser.Parse(
            """
            [1000,1000]<0,500,0>你<500,500,0>好
            [1000,1000]Hello
            """);
        var line = Assert.Single(doc.Lines);
        Assert.Equal("你好", line.Text);
        Assert.Equal("Hello", line.Translation);
    }

    [Fact]
    public void HuaweiHmrcTwoParamWordMarksAndInlineCaretTranslationAreParsed()
    {
        var doc = KrcParser.Parse(
            "[780,3060]<0,220>And<220,300> I'll<520,220> be<740,340> waiting ^我会在太阳的阴影里等候");
        var line = Assert.Single(doc.Lines);
        Assert.True(doc.Synced);
        Assert.Equal(780, line.TimeMs);
        Assert.Equal(3060, line.DurationMs);
        Assert.Equal("And I'll be waiting", line.Text);
        Assert.Equal("我会在太阳的阴影里等候", line.Translation);
        Assert.Equal(4, line.Segments!.Count);
        Assert.Equal(780, line.Segments[0].TimeMs);
        Assert.Equal(220, line.Segments[0].DurationMs);
        Assert.Equal("And", line.Segments[0].Text);
        Assert.Equal(1520, line.Segments[3].TimeMs);
        Assert.Equal(340, line.Segments[3].DurationMs);
        Assert.Equal(" waiting", line.Segments[3].Text);
    }

    [Fact]
    public void EmptyOrMetadataOnlyInputYieldsNoLyrics()
    {
        Assert.Empty(KrcParser.Parse(null).Lines);
        Assert.Empty(KrcParser.Parse("   ").Lines);
        Assert.Empty(KrcParser.Parse("[ti:只有元数据]").Lines);
        Assert.False(KrcParser.Parse("[ti:只有元数据]").Synced);
    }

    [Fact]
    public void KugouDownloadUrlCanRequestTheKrcContainer()
    {
        Assert.Matches(new Regex("fmt=krc"), LyricsProvider.KugouDownloadUrl("42", "KEY", "krc"));
        Assert.Matches(new Regex("fmt=lrc"), LyricsProvider.KugouDownloadUrl("42", "KEY"));
    }

    [Fact]
    public void Base64ContentIsDecodedToRawBytesExactlyOnce()
    {
        var bytes = new byte[] { 0x6b, 0x72, 0x63, 0x31, 0x00, 0xff };
        var payload = System.Text.Json.JsonDocument.Parse(
            $$"""{"content":"{{Convert.ToBase64String(bytes)}}"}""").RootElement.Clone();
        Assert.Equal(bytes, LyricsProvider.KugouContentBytes(payload));
        Assert.Null(LyricsProvider.KugouContentBytes(
            System.Text.Json.JsonDocument.Parse("""{"content":"@@@"}""").RootElement.Clone()));
    }
}
