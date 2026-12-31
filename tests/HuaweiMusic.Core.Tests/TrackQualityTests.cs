using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class TrackQualityTests
{
    [Fact]
    public void MapsEveryServedQualityTypeCodeToItsTier()
    {
        Assert.Equal(Quality.Standard, TrackQuality.ConfirmedPlaybackQuality("1"));
        Assert.Equal(Quality.Hq, TrackQuality.ConfirmedPlaybackQuality("2"));
        Assert.Equal(Quality.Lossless, TrackQuality.ConfirmedPlaybackQuality("3"));
        Assert.Equal(Quality.HiRes, TrackQuality.ConfirmedPlaybackQuality("5"));
        Assert.Equal(Quality.HiRes, TrackQuality.ConfirmedPlaybackQuality("6"));
        Assert.Equal(Quality.Ultra, TrackQuality.ConfirmedPlaybackQuality("7"));
    }

    [Fact]
    public void NumericCodesFromTheServiceAreAcceptedToo()
    {
        Assert.Equal(Quality.Standard, TrackQuality.ConfirmedPlaybackQuality(TestJson.Parse("1")));
        Assert.Equal(Quality.Lossless, TrackQuality.ConfirmedPlaybackQuality(TestJson.Parse("3")));
        Assert.Equal(Quality.HiRes, TrackQuality.ConfirmedPlaybackQuality(TestJson.Parse("5")));
        Assert.Equal(Quality.Ultra, TrackQuality.ConfirmedPlaybackQuality(TestJson.Parse("7")));
    }

    [Fact]
    public void UnknownMissingOrUnsupportedCodesAreNeverAdvertised()
    {
        Assert.Null(TrackQuality.ConfirmedPlaybackQuality((string?)null));
        foreach (var value in new[] { "null", "\"\"", "\"0\"", "\"4\"", "\"15\"", "\"17\"", "\"audio/flac\"", "\"lossless\"" })
        {
            Assert.Null(TrackQuality.ConfirmedPlaybackQuality(TestJson.Parse(value)));
        }
    }
}
