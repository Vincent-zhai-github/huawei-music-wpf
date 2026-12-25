namespace HuaweiMusic.Core.Tests;

public sealed class SessionExpiryTests
{
    private const string Sample = "20261021101354";

    private static readonly long AsUtc =
        new DateTimeOffset(2026, 10, 21, 10, 13, 54, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static readonly long AsLocal =
        new DateTimeOffset(2026, 10, 21, 10, 13, 54, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 10, 21)))
            .ToUnixTimeMilliseconds();

    [Fact]
    public void ExpiryBoundIsTheLaterOfUtcAndLocalReadings()
    {
        Assert.Equal(Math.Max(AsUtc, AsLocal), SessionExpiry.MusicExpiryBound(Sample));
    }

    [Fact]
    public void ExpiryIsOnlyReportedAfterTheLatestPossibleReadingHasPassed()
    {
        Assert.False(SessionExpiry.MusicSessionExpired(Sample, AsUtc - 1));
        Assert.True(SessionExpiry.MusicSessionExpired(Sample, AsUtc + 15 * 3600_000));
        Assert.Equal(
            SessionExpiry.MusicSessionExpired(Sample, DateTimeOffset.Now.ToUnixTimeMilliseconds()),
            SessionExpiry.MusicSessionExpired(Sample));
    }

    [Fact]
    public void MalformedExpireTimeNeverReportsExpiry()
    {
        string?[] malformed =
        [
            null,
            "",
            "2026102110135",
            "202610211013540",
            "abcdefgh",
            "20261321000000",
            "20260431000000",
            "00000101000000",
        ];
        foreach (var value in malformed)
        {
            Assert.Null(SessionExpiry.MusicExpiryBound(value));
            Assert.False(SessionExpiry.MusicSessionExpired(value, DateTimeOffset.Now.ToUnixTimeMilliseconds()));
        }
    }
}
