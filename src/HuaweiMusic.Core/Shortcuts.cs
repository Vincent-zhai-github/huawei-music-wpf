using System.Text.Json;
using System.Text.Json.Serialization;

namespace HuaweiMusic.Core;

public sealed record ShortcutsSettings(
    [property: JsonPropertyName("play-pause")] string PlayPause,
    [property: JsonPropertyName("next")] string Next,
    [property: JsonPropertyName("previous")] string Previous,
    [property: JsonPropertyName("volume-up")] string VolumeUp,
    [property: JsonPropertyName("volume-down")] string VolumeDown,
    [property: JsonPropertyName("mute")] string Mute,
    [property: JsonPropertyName("like")] string Like);

public static class Shortcuts
{
    public static readonly string[] Actions =
    [
        "play-pause", "next", "previous", "volume-up", "volume-down", "mute", "like",
    ];

    public static readonly IReadOnlyDictionary<string, string> ActionLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["play-pause"] = "播放 / 暂停",
        ["next"] = "下一首",
        ["previous"] = "上一首",
        ["volume-up"] = "增大音量",
        ["volume-down"] = "减小音量",
        ["mute"] = "静音 / 取消静音",
        ["like"] = "收藏当前歌曲",
    };

    public static readonly ShortcutsSettings DefaultShortcuts = new(
        "Control+Alt+P", "Control+Alt+Right", "Control+Alt+Left", "Control+Alt+Up",
        "Control+Alt+Down", "Control+Alt+M", "Control+Alt+L");

    private const uint ModAlt = 1;
    private const uint ModControl = 2;
    private const uint ModShift = 4;
    private const uint ModWin = 8;
    private const uint ModNoRepeat = 0x4000;

    private static readonly HashSet<string> Modifiers = new(StringComparer.Ordinal)
    {
        "Control", "Ctrl", "Command", "Cmd", "CommandOrControl", "CmdOrCtrl", "Alt", "Option", "AltGr", "Shift", "Super", "Meta",
    };

    private static readonly HashSet<string> MainKeys = BuildMainKeys();

    private static readonly IReadOnlyDictionary<string, string> PrettyKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Control"] = "Ctrl",
        ["CommandOrControl"] = "Ctrl",
        ["CmdOrControl"] = "Ctrl",
        ["Command"] = "Cmd",
        ["Cmd"] = "Cmd",
        ["Alt"] = "Alt",
        ["Option"] = "Alt",
        ["AltGr"] = "AltGr",
        ["Shift"] = "Shift",
        ["Super"] = "Win",
        ["Meta"] = "Win",
        ["Left"] = "←",
        ["Right"] = "→",
        ["Up"] = "↑",
        ["Down"] = "↓",
        ["Space"] = "空格",
        ["Enter"] = "Enter",
        ["Tab"] = "Tab",
        ["Backspace"] = "Backspace",
        ["Delete"] = "Del",
        ["Insert"] = "Ins",
        ["Home"] = "Home",
        ["End"] = "End",
        ["PageUp"] = "PageUp",
        ["PageDown"] = "PageDown",
        ["Plus"] = "+",
        ["Minus"] = "-",
    };

    private static readonly IReadOnlyDictionary<string, uint> VirtualKeys = new Dictionary<string, uint>(StringComparer.Ordinal)
    {
        ["Space"] = 0x20,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Insert"] = 0x2D,
        ["Delete"] = 0x2E,
        ["Enter"] = 0x0D,
        ["Tab"] = 0x09,
        ["Backspace"] = 0x08,
        ["Plus"] = 0xBB,
        ["Minus"] = 0xBD,
    };

    public static bool IsValidAccelerator(string? accelerator)
    {
        if (string.IsNullOrEmpty(accelerator))
        {
            return false;
        }

        var tokens = accelerator.Split('+').Select(token => token.Trim()).Where(token => token.Length > 0).ToList();
        if (tokens.Count < 2)
        {
            return false;
        }

        if (!MainKeys.Contains(tokens[^1]))
        {
            return false;
        }

        var modifiers = tokens.Take(tokens.Count - 1).ToList();
        return modifiers.All(Modifiers.Contains) && modifiers.Any(token => token != "Shift");
    }

    public static ShortcutsSettings SanitizeShortcuts(JsonElement? input, ShortcutsSettings? fallback = null)
    {
        var baseSettings = fallback ?? DefaultShortcuts;
        var covered = new Dictionary<string, string>(StringComparer.Ordinal);
        var taken = new Dictionary<string, string>(StringComparer.Ordinal);
        if (input is { ValueKind: JsonValueKind.Object } source)
        {
            foreach (var action in Actions)
            {
                if (!source.TryGetProperty(action, out var raw) || raw.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var text = raw.GetString() ?? string.Empty;
                if (text.Length == 0)
                {
                    covered[action] = string.Empty;
                    continue;
                }

                if (!IsValidAccelerator(text))
                {
                    continue;
                }

                if (taken.ContainsKey(text))
                {
                    covered[action] = string.Empty;
                }
                else
                {
                    taken[text] = action;
                    covered[action] = text;
                }
            }
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in Actions)
        {
            if (covered.TryGetValue(action, out var direct))
            {
                values[action] = direct;
                continue;
            }

            var raw = ValueOf(baseSettings, action);
            if (IsValidAccelerator(raw) && !taken.ContainsKey(raw))
            {
                taken[raw] = action;
                values[action] = raw;
            }
            else
            {
                values[action] = string.Empty;
            }
        }

        return new ShortcutsSettings(
            values["play-pause"], values["next"], values["previous"], values["volume-up"],
            values["volume-down"], values["mute"], values["like"]);
    }

    public static IReadOnlyList<(string Accelerator, string Action)> ShortcutCommands(ShortcutsSettings? shortcuts)
    {
        var list = new List<(string, string)>();
        if (shortcuts == null)
        {
            return list;
        }

        foreach (var action in Actions)
        {
            var accelerator = ValueOf(shortcuts, action);
            if (accelerator.Length > 0 && IsValidAccelerator(accelerator))
            {
                list.Add((accelerator, action));
            }
        }

        return list;
    }

    public static string DescribeAccelerator(string? accelerator)
    {
        if (string.IsNullOrEmpty(accelerator))
        {
            return "未设置";
        }

        return string.Join(" + ", accelerator.Split('+')
            .Select(token => token.Trim())
            .Select(token => PrettyKeys.TryGetValue(token, out var label) ? label : token));
    }

    public static bool TryParseAccelerator(string accelerator, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (!IsValidAccelerator(accelerator))
        {
            return false;
        }

        var tokens = accelerator.Split('+').Select(token => token.Trim()).Where(token => token.Length > 0).ToList();
        foreach (var token in tokens.Take(tokens.Count - 1))
        {
            modifiers |= token switch
            {
                "Control" or "Ctrl" or "CommandOrControl" or "CmdOrControl" => ModControl,
                "Command" or "Cmd" or "Super" or "Meta" => ModWin,
                "Alt" or "Option" or "AltGr" => ModAlt,
                "Shift" => ModShift,
                _ => 0,
            };
        }

        var main = tokens[^1];
        if (main.Length == 1 && char.IsAsciiLetterOrDigit(main[0]))
        {
            virtualKey = char.ToUpperInvariant(main[0]);
        }
        else if (main.Length > 1 && main[0] == 'F' && uint.TryParse(main[1..], out var function) && function is >= 1 and <= 24)
        {
            virtualKey = 0x70 + function - 1;
        }
        else if (!VirtualKeys.TryGetValue(main, out virtualKey))
        {
            return false;
        }

        return true;
    }

    public static string ValueOf(ShortcutsSettings settings, string action)
    {
        var value = action switch
        {
            "play-pause" => settings.PlayPause,
            "next" => settings.Next,
            "previous" => settings.Previous,
            "volume-up" => settings.VolumeUp,
            "volume-down" => settings.VolumeDown,
            "mute" => settings.Mute,
            "like" => settings.Like,
            _ => string.Empty,
        };
        return value ?? string.Empty;
    }

    private static HashSet<string> BuildMainKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < 26; index++)
        {
            keys.Add(((char)('A' + index)).ToString());
        }

        for (var index = 0; index < 10; index++)
        {
            keys.Add(index.ToString());
        }

        for (var index = 1; index <= 24; index++)
        {
            keys.Add($"F{index}");
        }

        keys.UnionWith(new[]
        {
            "Space", "Left", "Right", "Up", "Down", "Home", "End", "PageUp", "PageDown",
            "Insert", "Delete", "Enter", "Tab", "Backspace", "Plus", "Minus",
        });
        return keys;
    }
}
