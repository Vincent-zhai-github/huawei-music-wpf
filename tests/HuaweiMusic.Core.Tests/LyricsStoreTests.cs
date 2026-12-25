using System.Text;
using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class LyricsStoreTests
{
    [Fact]
    public void LyricFilesDecodeAsUtf8WithOrWithoutBomAndUtf16WithBom()
    {
        var text = "[00:01.00]第一句";
        Assert.Equal(text, LyricsStore.DecodeLyricsFile(Encoding.UTF8.GetBytes(text)));
        Assert.Equal(
            text,
            LyricsStore.DecodeLyricsFile(new byte[] { 0xef, 0xbb, 0xbf }.Concat(Encoding.UTF8.GetBytes(text)).ToArray()));
        Assert.Equal(
            text,
            LyricsStore.DecodeLyricsFile(new byte[] { 0xff, 0xfe }.Concat(Encoding.Unicode.GetBytes(text)).ToArray()));
        Assert.Equal("[", LyricsStore.DecodeLyricsFile([0xfe, 0xff, 0x00, 0x5b]));
    }

    [Fact]
    public void GbkLyricFilesFallBackInsteadOfTurningIntoReplacementCharacters()
    {
        Assert.Equal("中文", LyricsStore.DecodeLyricsFile([0xd6, 0xd0, 0xce, 0xc4]));
        Assert.Equal(string.Empty, LyricsStore.DecodeLyricsFile([]));
    }

    [Fact]
    public void CacheKeysAreStableCollisionResistantAndFilesystemSafe()
    {
        Assert.Equal(LyricsStore.CacheKey("track:123/abc"), LyricsStore.CacheKey("track:123/abc"));
        Assert.NotEqual(LyricsStore.CacheKey("a"), LyricsStore.CacheKey("b"));
        Assert.Matches("^[0-9a-f]{32}$", LyricsStore.CacheKey("anything"));
    }

    [Fact]
    public void CachedDocumentsAreReValidatedBeforeUse()
    {
        var valid = LyricsStore.SanitizeLyricsDoc(Parse("""{"synced":true,"lines":[{"timeMs":1000,"text":"a"}]}"""));
        Assert.NotNull(valid);
        Assert.True(valid.Synced);
        var line = Assert.Single(valid.Lines);
        Assert.Equal(1000, line.TimeMs);
        Assert.Equal("a", line.Text);

        Assert.Null(LyricsStore.SanitizeLyricsDoc(null));
        Assert.Null(LyricsStore.SanitizeLyricsDoc(Parse("""{"synced":"yes","lines":[]}""")));
        Assert.Null(LyricsStore.SanitizeLyricsDoc(Parse("""{"synced":true,"lines":[{"text":42}]}""")));
        Assert.Null(LyricsStore.SanitizeLyricsDoc(Parse("""{"synced":true,"lines":[]}""")));

        var stripped = LyricsStore.SanitizeLyricsDoc(
            Parse("""{"synced":false,"lines":[{"timeMs":null,"text":"x","evil":"xxxxxxxxxx"}],"extra":{"a":1}}"""));
        Assert.NotNull(stripped);
        Assert.False(stripped.Synced);
        Assert.Null(stripped.Source);
        var strippedLine = Assert.Single(stripped.Lines);
        Assert.Null(strippedLine.TimeMs);
        Assert.Equal("x", strippedLine.Text);
        Assert.Null(strippedLine.Translation);
        Assert.Null(strippedLine.Segments);
    }

    [Fact]
    public void CachedTranslationsSegmentsAndSourceSurviveValidation()
    {
        var doc = LyricsStore.SanitizeLyricsDoc(Parse(
            """{"synced":true,"source":"kugou","matchedTitle":"安静","lines":[{"timeMs":1000,"text":"第一句","translation":"line one","segments":[{"timeMs":1000,"text":"第一"},{"timeMs":1200,"text":"句"}]}]}"""));
        Assert.NotNull(doc);
        Assert.Equal("kugou", doc.Source);
        Assert.Equal("安静", doc.MatchedTitle);
        Assert.Equal("line one", doc.Lines[0].Translation);
        Assert.Equal(2, doc.Lines[0].Segments!.Count);
    }

    [Fact]
    public void AbsurdlyLongCachedPayloadsAreTruncated()
    {
        var linesJson = string.Join(",", Enumerable.Range(0, 5000)
            .Select(index => $$"""{"timeMs":{{index * 1000}},"text":"line {{index}}"}"""));
        var doc = LyricsStore.SanitizeLyricsDoc(Parse($$"""{"synced":true,"lines":[{{linesJson}}]}"""));
        Assert.NotNull(doc);
        Assert.Equal(4000, doc.Lines.Count);

        var longText = LyricsStore.SanitizeLyricsDoc(
            Parse($$"""{"synced":false,"lines":[{"timeMs":null,"text":"{{new string('x', 5000)}}"}]}"""));
        Assert.NotNull(longText);
        Assert.Equal(2000, longText.Lines[0].Text.Length);
    }

    private static JsonElement Parse(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
