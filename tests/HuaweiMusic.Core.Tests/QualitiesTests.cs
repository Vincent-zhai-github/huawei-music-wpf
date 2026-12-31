namespace HuaweiMusic.Core.Tests;

public sealed class QualitiesTests
{
    [Fact]
    public void EveryTierHasCodeAndLabelAndCodeMappingRoundTrips()
    {
        Assert.Equal(new[] { Quality.Standard, Quality.Hq, Quality.Lossless, Quality.HiRes }, Qualities.Order);
        foreach (var quality in Qualities.Order)
        {
            Assert.Equal(typeof(string), Qualities.QualityCodeOf(quality)!.GetType());
            Assert.Equal(typeof(string), Qualities.LabelOf(quality).GetType());
            Assert.Equal(quality, Qualities.QualityFromCode(Qualities.QualityCodeOf(quality)));
        }

        Assert.Equal(Quality.HiRes, Qualities.QualityFromCode("5"));
        Assert.Equal(Quality.HiRes, Qualities.QualityFromCode("6"));
    }

    [Fact]
    public void QualityFromCodeRejectsUnknownCodesWithoutThrowing()
    {
        Assert.Null(Qualities.QualityFromCode("15"));
        Assert.Null(Qualities.QualityFromCode(null));
        Assert.Null(Qualities.QualityFromCode("audio/flac"));
    }

    [Fact]
    public void FallbackQualityPicksClosestAvailableTierPreferringAtOrBelowRequest()
    {
        Assert.Equal(
            Quality.HiRes,
            Qualities.FallbackQuality(Quality.Ultra, [Quality.Standard, Quality.Hq, Quality.Lossless, Quality.HiRes, Quality.Ultra]));
        Assert.Equal(
            Quality.Lossless,
            Qualities.FallbackQuality(Quality.HiRes, [Quality.Standard, Quality.Hq, Quality.Lossless]));
        Assert.Equal(Quality.Lossless, Qualities.FallbackQuality(Quality.Ultra, [Quality.Standard, Quality.Lossless]));
        Assert.Equal(Quality.Hq, Qualities.FallbackQuality(Quality.Lossless, [Quality.Standard, Quality.Hq]));
        Assert.Equal(Quality.Hq, Qualities.FallbackQuality(Quality.Standard, [Quality.Hq, Quality.Lossless]));
        Assert.Null(Qualities.FallbackQuality(Quality.Lossless, [Quality.Ultra]));
        Assert.Null(Qualities.FallbackQuality(Quality.Standard, []));
        Assert.Null(Qualities.FallbackQuality(Quality.Hq, null));
    }

    [Fact]
    public void LowerQualityStepsDownAcrossAvailableOrDefaultTiers()
    {
        Assert.Equal(Quality.HiRes, Qualities.LowerQuality(Quality.Ultra));
        Assert.Equal(Quality.Lossless, Qualities.LowerQuality(Quality.HiRes));
        Assert.Equal(Quality.Hq, Qualities.LowerQuality(Quality.Lossless));
        Assert.Equal(Quality.Standard, Qualities.LowerQuality(Quality.Hq));
        Assert.Null(Qualities.LowerQuality(Quality.Standard));

        Assert.Equal(Quality.Standard, Qualities.LowerQuality(Quality.Lossless, [Quality.Standard, Quality.Lossless]));
        Assert.Null(Qualities.LowerQuality(Quality.Hq, [Quality.Hq, Quality.Lossless]));
    }
}
