namespace HuaweiMusic.Core.Tests;

public sealed class LyricsParserTests
{
    private static LyricsDoc Parse(string raw)
    {
        return LyricsParser.Parse(raw);
    }

    [Fact]
    public void MultiTimestampLinesExpandAndSortByTime()
    {
        var result = Parse("[00:12.00]副歌\n[00:01.50]开场\n[00:05.00][00:20.00]重复");
        Assert.True(result.Synced);
        Assert.Equal(
            new[] { (1500.0, "开场"), (5000.0, "重复"), (12000.0, "副歌"), (20000.0, "重复") },
            result.Lines.Select(line => (line.TimeMs ?? -1, line.Text)).ToArray());
    }

    [Fact]
    public void OffsetShiftsEveryTimestampAndIsNotALyricLine()
    {
        var result = Parse("[offset:-500]\n[00:02.000]歌词");
        var line = Assert.Single(result.Lines);
        Assert.Equal(1500, line.TimeMs);
        Assert.Equal("歌词", line.Text);
    }

    [Fact]
    public void CentisecondPrecisionIsReadAsHundredths()
    {
        var result = Parse("[00:03.25]两位小数");
        Assert.Equal(3250, result.Lines[0].TimeMs);
    }

    [Fact]
    public void PlainTextLyricsStayUnsyncedAndKeepTheirOrder()
    {
        var result = Parse("第一行\n第二行\n");
        Assert.False(result.Synced);
        Assert.Equal(new[] { "第一行", "第二行" }, result.Lines.Select(line => line.Text));
        Assert.All(result.Lines, line => Assert.Null(line.TimeMs));
    }

    [Fact]
    public void EmptyPayloadsReturnAnEmptyUnsyncedDocument()
    {
        Assert.Empty(Parse("").Lines);
        Assert.False(Parse("").Synced);
        Assert.Empty(Parse(null!).Lines);
        Assert.False(Parse(null!).Synced);
    }

    [Fact]
    public void ActiveLyricIndexTracksPlaybackPositionAndBoundaries()
    {
        var lines = Parse("[00:01.00]a\n[00:02.00]b\n[00:03.00]c").Lines;
        Assert.Equal(-1, LyricsParser.ActiveIndex(lines, 0));
        Assert.Equal(0, LyricsParser.ActiveIndex(lines, 1000));
        Assert.Equal(1, LyricsParser.ActiveIndex(lines, 2999));
        Assert.Equal(2, LyricsParser.ActiveIndex(lines, 99_000));
        Assert.Equal(-1, LyricsParser.ActiveIndex(Array.Empty<LyricLine>(), 5000));
    }

    [Fact]
    public void WordLevelMarksBecomeSegmentsWithoutLeakingIntoTheLineText()
    {
        var result = Parse("[00:10.00]<00:10.00>原来<00:10.60>你<00:11.20>也在这里");
        Assert.True(result.Synced);
        Assert.Equal("原来你也在这里", result.Lines[0].Text);
        var segments = result.Lines[0].Segments!;
        Assert.Equal(3, segments.Count);
        Assert.Equal(10_000, segments[0].TimeMs);
        Assert.Equal("原来", segments[0].Text);
        Assert.Equal(10_600, segments[1].TimeMs);
        Assert.Equal("你", segments[1].Text);
        Assert.Equal(11_200, segments[2].TimeMs);
        Assert.Equal("也在这里", segments[2].Text);
    }

    [Fact]
    public void ASecondLineSharingTheExactTimestampBecomesATranslation()
    {
        var result = Parse("[00:05.00]Hello world\n[00:05.00]你好世界\n[00:09.00]Next");
        Assert.Equal(
            new[] { (5000.0, "Hello world", "你好世界"), (9000.0, "Next", (string?)null) },
            result.Lines.Select(line => (line.TimeMs ?? -1, line.Text, line.Translation)).ToArray());
    }

    [Fact]
    public void InlineCaretSeparatesOriginalTextAndTranslation()
    {
        var result = Parse("[00:00.81]And I'll be waiting in the shadow of the sun ^我会在太阳的阴影里等候");
        var line = Assert.Single(result.Lines);
        Assert.Equal(810, line.TimeMs);
        Assert.Equal("And I'll be waiting in the shadow of the sun", line.Text);
        Assert.Equal("我会在太阳的阴影里等候", line.Translation);
    }

    [Fact]
    public void IdenticalDuplicateStampsAreDroppedInsteadOfFakedAsATranslation()
    {
        var result = Parse("[00:05.00]副歌\n[00:05.00]副歌");
        var line = Assert.Single(result.Lines);
        Assert.Equal(5000, line.TimeMs);
        Assert.Equal("副歌", line.Text);
        Assert.Null(line.Translation);
    }

    [Fact]
    public void MetadataHeadersNeverBecomeLyricLines()
    {
        var result = Parse("[ti:歌名]\n[ar:歌手]\n[al:专辑]\n[by:某人]\n[00:01.00]正文");
        var line = Assert.Single(result.Lines);
        Assert.Equal(1000, line.TimeMs);
        Assert.Equal("正文", line.Text);
        Assert.Empty(Parse("[ti:只有元数据]").Lines);
    }

    [Fact]
    public void WordMarksSurviveOnPlainTextLyricsAsWell()
    {
        var result = Parse("<00:01.00>逐字\n<00:02.00>纯文本");
        Assert.False(result.Synced);
        Assert.Equal(new[] { "逐字", "纯文本" }, result.Lines.Select(line => line.Text));
        Assert.Equal(1000, result.Lines[0].Segments![0].TimeMs);
    }

    [Fact]
    public void SungSegmentCountFollowsTheWordTimelineBoundaries()
    {
        var segments = Parse("[00:10.00]<00:10.00>原来<00:10.60>你<00:11.20>也在这里").Lines[0].Segments;
        Assert.Equal(0, LyricsParser.SungSegments(segments, 9_999));
        Assert.Equal(1, LyricsParser.SungSegments(segments, 10_000));
        Assert.Equal(1, LyricsParser.SungSegments(segments, 10_599));
        Assert.Equal(2, LyricsParser.SungSegments(segments, 10_600));
        Assert.Equal(3, LyricsParser.SungSegments(segments, 99_000));
        Assert.Equal(0, LyricsParser.SungSegments(null, 10_000));
        Assert.Equal(0, LyricsParser.SungSegments(segments, double.NaN));
    }

    [Fact]
    public void SweepProgressInterpolatesSmoothlyAcrossLrcWordSegments()
    {
        var doc = Parse("[00:10.00]<00:10.00>原来<00:10.60>你<00:11.20>也在这里\n[00:12.40]下一句");
        var segments = doc.Lines[0].Segments;
        var lineEnd = LyricsParser.LineEndMs(doc.Lines, 0);
        Assert.Equal(12_400, lineEnd);

        var before = LyricsParser.ComputeSweepProgress(segments, 9_900, lineEnd);
        Assert.Equal(0, before.CompletedChars);
        Assert.Equal(0, before.ActiveCharLength);

        var midFirst = LyricsParser.ComputeSweepProgress(segments, 10_300, lineEnd);
        Assert.Equal(0, midFirst.CompletedChars);
        Assert.Equal(0, midFirst.ActiveCharStart);
        Assert.Equal(2, midFirst.ActiveCharLength);
        Assert.Equal(0.5, midFirst.ActiveFraction, 3);

        var midSecond = LyricsParser.ComputeSweepProgress(segments, 10_900, lineEnd);
        Assert.Equal(2, midSecond.CompletedChars);
        Assert.Equal(2, midSecond.ActiveCharStart);
        Assert.Equal(1, midSecond.ActiveCharLength);
        Assert.Equal(0.5, midSecond.ActiveFraction, 3);

        var midLast = LyricsParser.ComputeSweepProgress(segments, 11_800, lineEnd);
        Assert.Equal(3, midLast.CompletedChars);
        Assert.Equal(3, midLast.ActiveCharStart);
        Assert.Equal(4, midLast.ActiveCharLength);
        Assert.Equal(0.5, midLast.ActiveFraction, 3);

        var after = LyricsParser.ComputeSweepProgress(segments, 13_000, lineEnd);
        Assert.Equal(7, after.CompletedChars);
        Assert.Equal(0, after.ActiveCharLength);
    }

    [Fact]
    public void SweepProgressRespectsExplicitSegmentDurationAndGaps()
    {
        var segments = new[]
        {
            new LyricSegment(1000, "你", 300),
            new LyricSegment(1500, "好", 400),
        };

        var inFirst = LyricsParser.ComputeSweepProgress(segments, 1150);
        Assert.Equal(0, inFirst.CompletedChars);
        Assert.Equal(1, inFirst.ActiveCharLength);
        Assert.Equal(0.5, inFirst.ActiveFraction, 3);

        var inGap = LyricsParser.ComputeSweepProgress(segments, 1400);
        Assert.Equal(1, inGap.CompletedChars);
        Assert.Equal(0, inGap.ActiveCharLength);

        var inSecond = LyricsParser.ComputeSweepProgress(segments, 1700);
        Assert.Equal(1, inSecond.CompletedChars);
        Assert.Equal(1, inSecond.ActiveCharStart);
        Assert.Equal(1, inSecond.ActiveCharLength);
        Assert.Equal(0.5, inSecond.ActiveFraction, 3);
    }
}
