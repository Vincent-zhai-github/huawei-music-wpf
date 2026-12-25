using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

internal static class TestJson
{
    public static JsonElement Parse(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
