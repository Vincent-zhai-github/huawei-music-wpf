using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HuaweiMusic.Core.Tests;

public sealed class LyricsProviderTests
{
    private static readonly LyricsQuery Query = new("假如", "信乐团", null, 264);

    private static JsonElement Json(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static LyricCandidate Candidate(string title, string[] artists, double? duration)
    {
        return new LyricCandidate(title, artists, duration);
    }

    [Fact]
    public void AnExactTitleArtistAndDurationScoresHighest()
    {
        var score = LyricsProvider.ScoreCandidate(Candidate("假如", ["信乐团"], 264), Query);
        Assert.NotNull(score);
        Assert.True(score >= 2.8, score.ToString());
    }

    [Fact]
    public void BracketSuffixesAndPunctuationAreIgnoredWhenComparingTitles()
    {
        Assert.Equal(LyricsProvider.NormalizeName("安静 (Live)"), LyricsProvider.NormalizeName("安静"));
        Assert.Equal("bohemianrhapsody", LyricsProvider.NormalizeName("Bohemian Rhapsody"));
        var score = LyricsProvider.ScoreCandidate(Candidate("假如（Live版）", ["信乐团"], 259), Query);
        Assert.NotNull(score);
        Assert.True(score >= 2.2, score.ToString());
    }

    [Fact]
    public void ASongThatMerelyContainsTheTitleIsRejectedUnlessTheDurationAgrees()
    {
        Assert.Null(LyricsProvider.ScoreCandidate(
            Candidate("安静下来", ["周杰伦"], 240),
            new LyricsQuery("安静", "周杰伦", null, 325)));
        Assert.NotNull(LyricsProvider.ScoreCandidate(
            Candidate("安静 (安静下来版)", ["周杰伦"], 325),
            new LyricsQuery("安静", "周杰伦", null, 325)));
    }

    [Fact]
    public void ADifferentArtistIsAlwaysRejected()
    {
        Assert.Null(LyricsProvider.ScoreCandidate(Candidate("假如", ["五月天"], 264), Query));
        Assert.Null(LyricsProvider.ScoreCandidate(
            new LyricCandidate("假如", Array.Empty<string>(), 264, Artist: "五月天"), Query));
    }

    [Fact]
    public void ACoverByAnotherArtistIsNeverAcceptedButMultiArtistCreditsStillMatch()
    {
        Assert.NotNull(LyricsProvider.ScoreCandidate(
            Candidate("朵", ["张大为", "赵雷"], 293),
            new LyricsQuery("朵", "赵雷", null, 292)));
        Assert.Null(LyricsProvider.ScoreCandidate(
            Candidate("朵", ["某个翻唱"], 292),
            new LyricsQuery("朵", "赵雷", null, 292)));
    }

    [Fact]
    public void PickCandidateReturnsTheBestGroundedCandidateAndDropsWeakOnes()
    {
        var candidates = new[]
        {
            Candidate("假如", ["信乐团"], 288),
            Candidate("假如", ["信乐团"], 264),
            Candidate("假如爱有天意", ["李健"], 264),
        };
        var picked = LyricsProvider.PickCandidate(candidates, Query);
        Assert.NotNull(picked);
        Assert.Equal(264, picked.Candidate.DurationSeconds);
        Assert.Null(LyricsProvider.PickCandidate([Candidate("别的歌", ["信乐团"], 264)], Query));
        Assert.Null(LyricsProvider.PickCandidate(null, Query));
    }

    [Fact]
    public void KugouCandidateMappingKeepsOnlyUsableRows()
    {
        var candidates = LyricsProvider.KugouCandidates(Json(
            """
            {"data":{"lists":[
            {"SongName":"安静","SingerName":"周杰伦","Duration":334,"FileHash":"ABC"},
            {"SongName":"安静","SingerName":"周杰伦","FileHash":"NOHASH"},
            {"SongName":"","FileHash":"EMPTY"}]}}
            """));
        Assert.Equal(new[] { "ABC", "NOHASH" }, candidates.Select(row => row.Hash));
        Assert.Equal(["周杰伦"], candidates[0].Artists);
        Assert.Null(candidates[1].DurationSeconds);
        Assert.Empty(LyricsProvider.KugouCandidates(Json("{}")));
    }

    [Fact]
    public void KugouLyricIndexAndDownloadUrlsCarryTheSignedIdentifiers()
    {
        Assert.Matches(
            new Regex("^https://songsearch\\.kugou\\.com/song_search_v2\\?"),
            LyricsProvider.KugouSearchUrl(Query));
        Assert.Matches(
            new Regex("keyword=假如 信乐团"),
            Uri.UnescapeDataString(LyricsProvider.KugouSearchUrl(Query).Replace("+", " ")));
        Assert.Matches(new Regex("hash=ABC"), LyricsProvider.KugouLyricSearchUrl("ABC"));
        Assert.Matches(new Regex("id=42&accesskey=KEY&fmt=lrc"), LyricsProvider.KugouDownloadUrl("42", "KEY"));

        var rows = LyricsProvider.KugouCandidatesById(Json(
            """{"candidates":[{"id":1,"accesskey":"K","song":"安静","singer":"周杰伦","duration":334417},{"id":2}]}"""));
        Assert.Single(rows);
        Assert.Equal("1", rows[0].Id);
        Assert.Equal("K", rows[0].AccessKey);
        Assert.Equal("安静", rows[0].Title);
        Assert.Equal(["周杰伦"], rows[0].Artists);
        Assert.Equal(334.417, rows[0].DurationSeconds);
    }

    [Fact]
    public void KugouLyricsArriveBase64EncodedOptionallyWithABom()
    {
        var lrc = "[00:01.00]第一句";
        Assert.Equal(
            lrc,
            LyricsProvider.DecodeKugouLyrics(Json($$"""{"content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes(lrc))}}"}""")));
        Assert.Equal(
            lrc,
            LyricsProvider.DecodeKugouLyrics(Json(
                $$"""{"content":"{{Convert.ToBase64String(Encoding.UTF8.GetBytes("\uFEFF" + lrc))}}"}""")));
        Assert.Null(LyricsProvider.DecodeKugouLyrics(Json("""{"content":""}""")));
        Assert.Null(LyricsProvider.DecodeKugouLyrics(Json("{}")));
    }

    [Fact]
    public void LrclibCandidatesDropInstrumentalsAndEmptyLyricRows()
    {
        var rows = LyricsProvider.LrclibCandidates(Json(
            """
            [
            {"trackName":"Bohemian Rhapsody","artistName":"Queen","duration":355,"syncedLyrics":"[00:01.00]x","plainLyrics":"x","instrumental":false},
            {"trackName":"Solo","artistName":"X","duration":100,"syncedLyrics":null,"plainLyrics":null,"instrumental":false},
            {"trackName":"Instrumental","artistName":"Y","duration":100,"syncedLyrics":"[00:01.00]x","instrumental":true}
            ]
            """));
        Assert.Single(rows);
        Assert.Matches(
            new Regex("q=假如 信乐团"),
            Uri.UnescapeDataString(LyricsProvider.LrclibSearchUrl(Query).Replace("+", " ")));
    }
}
