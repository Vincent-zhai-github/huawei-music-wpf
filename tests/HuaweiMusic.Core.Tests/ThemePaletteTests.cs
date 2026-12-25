namespace HuaweiMusic.Core.Tests;

public sealed class ThemePaletteTests
{
    private static double LightnessOf(string hex)
    {
        var rgb = ThemePalette.HexToRgb(hex)!;
        return ThemePalette.RgbToHsl(rgb[0], rgb[1], rgb[2]).Lightness;
    }

    [Fact]
    public void HexParsingAcceptsWithAndWithoutTheLeadingHash()
    {
        Assert.Equal(new[] { 200, 32, 46 }, ThemePalette.HexToRgb("#c8202e"));
        Assert.Equal(new[] { 200, 32, 46 }, ThemePalette.HexToRgb("c8202e"));
        Assert.Null(ThemePalette.HexToRgb("#c8202"));
        Assert.Null(ThemePalette.HexToRgb("red"));
        Assert.Null(ThemePalette.HexToRgb(null));
    }

    [Fact]
    public void HslRoundTripKeepsAHueAndAlwaysReturnsAValidHexColour()
    {
        var (h, s, l) = ThemePalette.RgbToHsl(200, 32, 46);
        Assert.Equal("#c8202e", ThemePalette.HslToHex(h, s, l));
        foreach (var hex in new[] { "#000000", "#ffffff", "#15803d", "#6d28d9" })
        {
            Assert.Matches("^#[0-9a-f]{6}$", ThemePalette.TintFromHex(hex).Accent);
        }
    }

    [Fact]
    public void ACustomTintDerivesLightDeepSoftAndShadowFromThePickedColour()
    {
        var tint = ThemePalette.TintFromHex("#2563eb");
        Assert.Equal("#2563eb", tint.Accent);
        Assert.NotEqual(tint.Light, tint.Accent);
        Assert.NotEqual(tint.Deep, tint.Accent);
        Assert.Matches("^rgba\\(37, 99, 235, 0\\.10\\)$", tint.Soft);
        Assert.Matches("^rgba\\(37, 99, 235, 0\\.30\\)$", tint.Line);
        Assert.True(LightnessOf(tint.Light) > LightnessOf(tint.Accent));
        Assert.True(LightnessOf(tint.Deep) < LightnessOf(tint.Accent));
    }

    [Fact]
    public void AnInvalidCustomColourFallsBackToTheDefaultRed()
    {
        Assert.Equal("#c8202e", ThemePalette.TintFromHex("not-a-colour").Accent);
    }

    [Fact]
    public void AChosenFontFamilyIsQuotedFirstWithTheFallbackStackAppended()
    {
        Assert.Equal(
            "\"Source Han Sans\", system-ui, sans-serif",
            ThemePalette.FontStackFor("Source Han Sans", "system-ui, sans-serif"));
        Assert.Equal("\"BadName\", sans-serif", ThemePalette.FontStackFor("Bad\"Name;}", "sans-serif"));
        Assert.Equal("sans-serif", ThemePalette.FontStackFor("   ", "sans-serif"));
        Assert.Equal("sans-serif", ThemePalette.FontStackFor(null, "sans-serif"));
    }

    [Fact]
    public void AccentPresetsMatchTheLegacyCssValues()
    {
        var red = ThemePalette.Accents["red"];
        Assert.Equal("#c8202e", red.Accent);
        Assert.Equal("#e0364a", red.Light);
        Assert.Equal("#a51724", red.Deep);
        Assert.Equal("rgba(200, 32, 46, 0.09)", red.Soft);
        Assert.Equal("rgba(200, 32, 46, 0.28)", red.Line);
        Assert.Equal("rgba(200, 32, 46, 0.28)", red.Shadow);
        Assert.Equal("#1d4ed8", ThemePalette.Accents["blue"].Deep);
        Assert.Equal("#22a05a", ThemePalette.Accents["green"].Light);
        Assert.Equal("rgba(180, 83, 9, 0.11)", ThemePalette.Accents["amber"].Soft);
        Assert.Equal("#5b21b6", ThemePalette.Accents["violet"].Deep);
    }

    [Fact]
    public void ADarkThemeUsesBrighterAccentsForPresetsAndCustomColours()
    {
        Assert.Equal("#c8202e", ThemePalette.ResolvePalette("red", null).Accent);
        var red = ThemePalette.ResolvePalette("red", null, ThemeMode.Dark);
        Assert.Equal("#e23a4c", red.Accent);
        Assert.Equal("#ff6e7c", red.Deep);
        Assert.True(LightnessOf(red.Accent) > LightnessOf("#c8202e"));
        Assert.Equal("#4d8dff", ThemePalette.ResolvePalette("blue", null, ThemeMode.Dark).Accent);

        var custom = ThemePalette.ResolvePalette(null, "#101820", ThemeMode.Dark);
        var lightness = LightnessOf(custom.Accent);
        Assert.InRange(lightness, 58, 72);
        Assert.True(lightness > LightnessOf("#101820"));
        var rgb = ThemePalette.HexToRgb(custom.Accent)!;
        Assert.True(ThemePalette.RgbToHsl(rgb[0], rgb[1], rgb[2]).Saturation >= 52);
        Assert.Matches(@"^rgba\(\d+, \d+, \d+, 0\.16\)$", custom.Soft);

        Assert.Equal("#c8202e", ThemePalette.ResolvePalette(null, "#c8202e", ThemeMode.Light).Accent);
    }
}
