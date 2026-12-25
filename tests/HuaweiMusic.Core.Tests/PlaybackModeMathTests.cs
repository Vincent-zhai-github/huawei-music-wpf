namespace HuaweiMusic.Core.Tests;

public sealed class PlaybackModeMathTests
{
    [Theory]
    [InlineData(false, RepeatMode.Off, PlaybackMode.Sequential)]
    [InlineData(false, RepeatMode.All, PlaybackMode.RepeatAll)]
    [InlineData(false, RepeatMode.One, PlaybackMode.RepeatOne)]
    [InlineData(true, RepeatMode.Off, PlaybackMode.Shuffle)]
    [InlineData(true, RepeatMode.All, PlaybackMode.Shuffle)]
    [InlineData(true, RepeatMode.One, PlaybackMode.Shuffle)]
    public void FromSettingsMapsShuffleFirstThenRepeat(bool shuffle, RepeatMode repeatMode, PlaybackMode expected)
    {
        Assert.Equal(expected, PlaybackModeMath.FromSettings(shuffle, repeatMode));
    }

    [Theory]
    [InlineData(PlaybackMode.Sequential, false, RepeatMode.Off)]
    [InlineData(PlaybackMode.RepeatAll, false, RepeatMode.All)]
    [InlineData(PlaybackMode.RepeatOne, false, RepeatMode.One)]
    [InlineData(PlaybackMode.Shuffle, true, RepeatMode.Off)]
    public void ToSettingsWritesBackToTheTwoStoredFields(PlaybackMode mode, bool shuffle, RepeatMode repeatMode)
    {
        Assert.Equal((shuffle, repeatMode), PlaybackModeMath.ToSettings(mode));
    }

    [Fact]
    public void RoundTrippingEveryModeThroughSettingsKeepsTheMode()
    {
        foreach (var mode in Enum.GetValues<PlaybackMode>())
        {
            var (shuffle, repeatMode) = PlaybackModeMath.ToSettings(mode);
            Assert.Equal(mode, PlaybackModeMath.FromSettings(shuffle, repeatMode));
        }
    }

    [Fact]
    public void NextCyclesSequentialRepeatAllRepeatOneShuffleAndBack()
    {
        Assert.Equal(PlaybackMode.RepeatAll, PlaybackModeMath.Next(PlaybackMode.Sequential));
        Assert.Equal(PlaybackMode.RepeatOne, PlaybackModeMath.Next(PlaybackMode.RepeatAll));
        Assert.Equal(PlaybackMode.Shuffle, PlaybackModeMath.Next(PlaybackMode.RepeatOne));
        Assert.Equal(PlaybackMode.Sequential, PlaybackModeMath.Next(PlaybackMode.Shuffle));
    }

    [Theory]
    [InlineData(PlaybackMode.Sequential, "顺序播放")]
    [InlineData(PlaybackMode.RepeatAll, "列表循环")]
    [InlineData(PlaybackMode.RepeatOne, "单曲循环")]
    [InlineData(PlaybackMode.Shuffle, "随机播放")]
    public void LabelsMatchTheChineseUiCopy(PlaybackMode mode, string expected)
    {
        Assert.Equal(expected, PlaybackModeMath.LabelOf(mode));
    }
}
