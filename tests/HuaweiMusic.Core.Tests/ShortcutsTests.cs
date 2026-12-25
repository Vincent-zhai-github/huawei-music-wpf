using System.Text.Json;

namespace HuaweiMusic.Core.Tests;

public sealed class ShortcutsTests
{
    private static JsonElement? Json(string? json)
    {
        return json == null ? null : JsonDocument.Parse(json).RootElement;
    }

    [Fact]
    public void AcceleratorsNeedAMainKeyAndOneNonShiftModifier()
    {
        Assert.True(Shortcuts.IsValidAccelerator("Control+Alt+P"));
        Assert.True(Shortcuts.IsValidAccelerator("Control+Alt+Left"));
        Assert.False(Shortcuts.IsValidAccelerator("Shift+A"));
        Assert.False(Shortcuts.IsValidAccelerator("A"));
        Assert.False(Shortcuts.IsValidAccelerator(""));
        Assert.False(Shortcuts.IsValidAccelerator("Control+Alt+"));
        Assert.False(Shortcuts.IsValidAccelerator("Control+Alt+Pause"));
        Assert.False(Shortcuts.IsValidAccelerator("Nonsense+P"));
        Assert.True(Shortcuts.IsValidAccelerator("Control+Control+P"));
    }

    [Fact]
    public void SanitizeKeepsKnownActionsDropsJunkAndResolvesDuplicates()
    {
        var clean = Shortcuts.SanitizeShortcuts(null);
        Assert.Equal(Shortcuts.DefaultShortcuts, clean);

        var cleaned = Shortcuts.SanitizeShortcuts(Json(
            """{"play-pause":"Control+Alt+9","next":"garbage","previous":"","mute":"Alt+F4","bogus":"Control+Alt+B","like":42}"""));
        Assert.Equal("Control+Alt+9", cleaned.PlayPause);
        Assert.Equal("Control+Alt+Right", cleaned.Next);
        Assert.Equal("", cleaned.Previous);
        Assert.Equal("Alt+F4", cleaned.Mute);
        Assert.Equal("Control+Alt+L", cleaned.Like);
    }

    [Fact]
    public void OneAcceleratorDrivesAtMostOneAction()
    {
        var cleaned = Shortcuts.SanitizeShortcuts(
            Json($$"""{"next":"{{Shortcuts.DefaultShortcuts.PlayPause}}"}"""));
        Assert.Equal(Shortcuts.DefaultShortcuts.PlayPause, cleaned.Next);
        Assert.Equal("", cleaned.PlayPause);

        var moved = Shortcuts.SanitizeShortcuts(
            Json($$"""{"play-pause":"","next":"{{Shortcuts.DefaultShortcuts.PlayPause}}"}"""));
        Assert.Equal("", moved.PlayPause);
        Assert.Equal(Shortcuts.DefaultShortcuts.PlayPause, moved.Next);
    }

    [Fact]
    public void ShortcutCommandsListOnlyValidNonEmptyBindings()
    {
        var commands = Shortcuts.ShortcutCommands(
            Shortcuts.SanitizeShortcuts(Json("""{"mute":"","next":"not a key"}""")));
        var accelerators = commands.Select(command => command.Accelerator).ToList();
        Assert.DoesNotContain("", accelerators);
        Assert.DoesNotContain("Control+Alt+M", accelerators);
        Assert.Equal(Shortcuts.Actions.Length - 1, commands.Count);
        Assert.All(commands, command => Assert.Contains(command.Action, Shortcuts.Actions));
    }

    [Fact]
    public void DescribeAcceleratorRendersReadableLabels()
    {
        Assert.Equal("Ctrl + Alt + ←", Shortcuts.DescribeAccelerator("Control+Alt+Left"));
        Assert.Equal("Ctrl + Alt + P", Shortcuts.DescribeAccelerator("Control+Alt+P"));
        Assert.Equal("未设置", Shortcuts.DescribeAccelerator(""));
    }

    [Fact]
    public void TryParseAcceleratorMapsModifiersAndVirtualKeys()
    {
        Assert.True(Shortcuts.TryParseAccelerator("Control+Alt+Left", out var modifiers, out var key));
        Assert.Equal(3u, modifiers);
        Assert.Equal(0x25u, key);
        Assert.True(Shortcuts.TryParseAccelerator("Control+Alt+F5", out _, out var functionKey));
        Assert.Equal(0x74u, functionKey);
        Assert.True(Shortcuts.TryParseAccelerator("Control+Alt+9", out _, out var digit));
        Assert.Equal(0x39u, digit);
        Assert.False(Shortcuts.TryParseAccelerator("", out _, out _));
    }
}
