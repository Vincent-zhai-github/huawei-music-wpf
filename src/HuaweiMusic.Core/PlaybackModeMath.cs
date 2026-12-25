namespace HuaweiMusic.Core;

public enum PlaybackMode
{
    Sequential,
    RepeatAll,
    RepeatOne,
    Shuffle,
}

public static class PlaybackModeMath
{
    public static PlaybackMode FromSettings(bool shuffle, RepeatMode repeatMode)
    {
        if (shuffle)
        {
            return PlaybackMode.Shuffle;
        }

        return repeatMode switch
        {
            RepeatMode.One => PlaybackMode.RepeatOne,
            RepeatMode.All => PlaybackMode.RepeatAll,
            _ => PlaybackMode.Sequential,
        };
    }

    public static (bool Shuffle, RepeatMode RepeatMode) ToSettings(PlaybackMode mode)
    {
        return mode switch
        {
            PlaybackMode.Shuffle => (true, RepeatMode.Off),
            PlaybackMode.RepeatAll => (false, RepeatMode.All),
            PlaybackMode.RepeatOne => (false, RepeatMode.One),
            _ => (false, RepeatMode.Off),
        };
    }

    public static PlaybackMode Next(PlaybackMode mode)
    {
        return mode switch
        {
            PlaybackMode.Sequential => PlaybackMode.RepeatAll,
            PlaybackMode.RepeatAll => PlaybackMode.RepeatOne,
            PlaybackMode.RepeatOne => PlaybackMode.Shuffle,
            _ => PlaybackMode.Sequential,
        };
    }

    public static string LabelOf(PlaybackMode mode)
    {
        return mode switch
        {
            PlaybackMode.RepeatAll => "列表循环",
            PlaybackMode.RepeatOne => "单曲循环",
            PlaybackMode.Shuffle => "随机播放",
            _ => "顺序播放",
        };
    }
}
