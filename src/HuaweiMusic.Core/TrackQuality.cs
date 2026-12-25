using System.Text.Json;

namespace HuaweiMusic.Core;

public static class TrackQuality
{
    public static Quality? ConfirmedPlaybackQuality(string? code)
    {
        return Qualities.QualityFromCode(code);
    }

    public static Quality? ConfirmedPlaybackQuality(in JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => Qualities.QualityFromCode(element.GetString()),
            JsonValueKind.Number => Qualities.QualityFromCode(element.GetRawText()),
            _ => null,
        };
    }
}
