using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class PreferencesStoreTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"music-preferences-{Guid.NewGuid():N}");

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

    [Theory]
    [InlineData(15, 10)]
    [InlineData(-15, -10)]
    [InlineData(1.26, 1.3)]
    [InlineData(-2.04, -2)]
    public void CleanOffsetClampsAndRoundsTenths(double input, double expected)
    {
        Assert.Equal(expected, PreferencesStore.CleanOffset(input));
        Assert.Equal(0, PreferencesStore.CleanOffset(double.NaN));
    }

    [Fact]
    public void SanitizeClampsOffsetsAndCapsTrackEntries()
    {
        var preferences = PreferencesStore.Sanitize(
            Parse("""{"offset":2.5,"trackOffsets":{"a":1.5,"b":-99,"c":"x"}}"""), PreferencesStore.Defaults);
        Assert.Equal(2.5, preferences.Offset);
        Assert.Equal(1.5, preferences.TrackOffsets["a"]);
        Assert.Equal(-10, preferences.TrackOffsets["b"]);
        Assert.Equal(2, preferences.TrackOffsets.Count);
    }

    [Fact]
    public async Task LoadReturnsDefaultsWhenNothingIsStored()
    {
        var loaded = await PreferencesStore.LoadAsync(_directory);
        Assert.Equal(0, loaded.Offset);
        Assert.Empty(loaded.TrackOffsets);
    }

    [Fact]
    public async Task SaveRoundTripsThroughSanitization()
    {
        var preferences = new LyricPreferences(
            1.5,
            new Dictionary<string, double> { ["track-1"] = -0.5, ["track-2"] = 40 });
        await PreferencesStore.SaveAsync(_directory, preferences);
        var loaded = await PreferencesStore.LoadAsync(_directory);
        Assert.Equal(1.5, loaded.Offset);
        Assert.Equal(-0.5, loaded.TrackOffsets["track-1"]);
        Assert.Equal(10, loaded.TrackOffsets["track-2"]);
    }

    private static JsonElement Parse(string json)
    {
        return JsonDocument.Parse(json).RootElement.Clone();
    }
}
