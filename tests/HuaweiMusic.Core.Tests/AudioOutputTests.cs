using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class AudioOutputTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"music-audio-out-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static JsonElement Parse(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    [Fact]
    public void AnEmptySavedIdFollowsTheSystemDefault()
    {
        var decision = AudioOutputResolver.Resolve("", new[] { "device-a", "device-b" });
        Assert.True(decision.FollowSystemDefault);
        Assert.Null(decision.EffectiveDeviceId);
        Assert.False(decision.ClearSavedDevice);

        var whitespace = AudioOutputResolver.Resolve("   ", new[] { "device-a" });
        Assert.True(whitespace.FollowSystemDefault);
        Assert.False(whitespace.ClearSavedDevice);

        var none = AudioOutputResolver.Resolve("device-a", Array.Empty<string>());
        Assert.True(none.FollowSystemDefault);
        Assert.True(none.ClearSavedDevice);
    }

    [Fact]
    public void AMatchingIdIsKeptAndComparedOrdinally()
    {
        var id = @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{8edbdd1a-023c-491e-bbba-12aba07956df}";
        var kept = AudioOutputResolver.Resolve(id, new[] { "other", id, "third" });
        Assert.False(kept.FollowSystemDefault);
        Assert.Equal(id, kept.EffectiveDeviceId);
        Assert.False(kept.ClearSavedDevice);

        var caseMismatch = AudioOutputResolver.Resolve(
            id.ToUpperInvariant(), new[] { id });
        Assert.True(caseMismatch.FollowSystemDefault);
        Assert.True(caseMismatch.ClearSavedDevice);
    }

    [Fact]
    public void AMissingIdFallsBackAndMarksTheSavedValueForClearing()
    {
        var decision = AudioOutputResolver.Resolve("gone-device", new[] { "device-a", "device-b" });
        Assert.True(decision.FollowSystemDefault);
        Assert.Null(decision.EffectiveDeviceId);
        Assert.True(decision.ClearSavedDevice);
    }

    [Fact]
    public void AudioOutputValuesAreSanitized()
    {
        var defaults = SettingsStore.Defaults.AudioOutput;
        var kept = SettingsStore.SanitizeAudioOutput(
            Parse(
                """{"deviceId":"\\\\?\\SWD#MMDEVAPI#kept","deviceName":"扬声器 (Realtek Audio)"}"""),
            defaults);
        Assert.Equal(@"\\?\SWD#MMDEVAPI#kept", kept.DeviceId);
        Assert.Equal("扬声器 (Realtek Audio)", kept.DeviceName);

        var cleaned = SettingsStore.SanitizeAudioOutput(
            Parse("""{"deviceId":"bad\u0007id","deviceName":"\u000b名\u0008称"}"""), defaults);
        Assert.DoesNotContain("\u0007", cleaned.DeviceId, StringComparison.Ordinal);
        Assert.Equal("badid", cleaned.DeviceId);
        Assert.Equal("名称", cleaned.DeviceName);

        var emptyStringClears = SettingsStore.SanitizeAudioOutput(
            Parse("""{"deviceId":"","deviceName":""}"""), defaults);
        Assert.Equal(string.Empty, emptyStringClears.DeviceId);
        Assert.Equal(string.Empty, emptyStringClears.DeviceName);

        var rejected = SettingsStore.SanitizeAudioOutput(
            Parse("""{"deviceId":7,"deviceName":false}"""), defaults);
        Assert.Equal(defaults.DeviceId, rejected.DeviceId);
        Assert.Equal(defaults.DeviceName, rejected.DeviceName);

        var truncated = SettingsStore.SanitizeAudioOutput(
            Parse(
                $$"""{"deviceId":"{{new string('x', 400)}}","deviceName":"{{new string('名', 200)}}"}"""),
            defaults);
        Assert.Equal(AudioOutputSettings.MaxDeviceIdLength, truncated.DeviceId.Length);
        Assert.Equal(AudioOutputSettings.MaxDeviceNameLength, truncated.DeviceName.Length);
    }

    [Fact]
    public void APartialAudioOutputPatchNeverResetsUnrelatedSettings()
    {
        var baseSettings = SettingsStore.Sanitize(
            Parse("""{"audioOutput":{"deviceId":"device-a","deviceName":"扬声器A"}}"""), SettingsStore.Defaults);
        Assert.Equal("device-a", baseSettings.AudioOutput.DeviceId);

        var next = SettingsStore.Sanitize(
            Parse("""{"volume":0.1}"""), baseSettings);
        Assert.Equal("device-a", next.AudioOutput.DeviceId);
        Assert.Equal("扬声器A", next.AudioOutput.DeviceName);
        Assert.Equal(0.1, next.Volume);

        var nameOnly = SettingsStore.Sanitize(
            Parse("""{"audioOutput":{"deviceName":"耳机B"}}"""), baseSettings);
        Assert.Equal("device-a", nameOnly.AudioOutput.DeviceId);
        Assert.Equal("耳机B", nameOnly.AudioOutput.DeviceName);
    }

    [Fact]
    public async Task SaveRoundTripsAudioOutputSettings()
    {
        var settings = SettingsStore.Defaults with
        {
            AudioOutput = new AudioOutputSettings(
                @"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{8edbdd1a-023c-491e-bbba-12aba07956df}",
                "HUAWEI FreeBuds Pro 4"),
        };
        await SettingsStore.SaveAsync(_directory, settings);
        Assert.Equal(settings, await SettingsStore.LoadAsync(_directory));
        var raw = await File.ReadAllTextAsync(Path.Combine(_directory, "settings.json"));
        Assert.Contains("\"deviceId\":", raw);
        Assert.Contains("\"deviceName\":\"HUAWEI FreeBuds Pro 4\"", raw);
    }

    [Fact]
    public void EndpointIdExtractsMmDeviceIdFromWinRtDeviceId()
    {
        Assert.Null(AudioOutputResolver.EndpointIdOf(null));
        Assert.Null(AudioOutputResolver.EndpointIdOf("   "));
        const string endpoint = "{0.0.0.00000000}.{8edbdd1a-023c-491e-bbba-12aba07956df}";
        Assert.Equal(endpoint, AudioOutputResolver.EndpointIdOf(endpoint));
        Assert.Equal(
            endpoint,
            AudioOutputResolver.EndpointIdOf(
                $@"\\?\SWD#MMDEVAPI#{endpoint}#{{e6327cad-dcec-4949-ae8a-991e976a79d2}}"));
        Assert.Equal("custom-id", AudioOutputResolver.EndpointIdOf("custom-id"));
    }
}
