namespace PcWorkbench.Mouse.Input;

/// <summary>Parses key combos like "Ctrl+Shift+T" into Windows virtual-key codes.</summary>
public static class KeyCombo
{
    private static readonly Dictionary<string, ushort> Keys = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<ushort, string> Names = [];

    static KeyCombo()
    {
        // The first name listed for a key is the one shown when formatting.
        (string Name, ushort Vk)[] named =
        [
            ("Ctrl", 0x11), ("Control", 0x11), ("Shift", 0x10), ("Alt", 0x12), ("Win", 0x5B), ("LWin", 0x5B), ("RWin", 0x5C),
            ("LShift", 0xA0), ("RShift", 0xA1), ("LCtrl", 0xA2), ("RCtrl", 0xA3), ("LAlt", 0xA4), ("RAlt", 0xA5),
            ("Backspace", 0x08), ("Tab", 0x09), ("Enter", 0x0D), ("Esc", 0x1B), ("Escape", 0x1B), ("CapsLock", 0x14),
            ("Space", 0x20), ("PageUp", 0x21), ("PageDown", 0x22), ("End", 0x23), ("Home", 0x24),
            ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28),
            ("PrintScreen", 0x2C), ("Insert", 0x2D), ("Delete", 0x2E), ("Del", 0x2E), ("Apps", 0x5D),
            ("BrowserBack", 0xA6), ("BrowserForward", 0xA7), ("BrowserRefresh", 0xA8),
            ("Mute", 0xAD), ("VolumeDown", 0xAE), ("VolumeUp", 0xAF),
            ("NextTrack", 0xB0), ("PrevTrack", 0xB1), ("Stop", 0xB2), ("PlayPause", 0xB3),
        ];
        foreach (var (name, vk) in named)
            Add(name, vk);
        for (var c = 'A'; c <= 'Z'; c++)
            Add(c.ToString(), c);
        for (var d = 0; d <= 9; d++)
            Add(d.ToString(), (ushort)('0' + d));
        for (var f = 1; f <= 24; f++)
            Add("F" + f, (ushort)(0x70 + f - 1));
        for (var n = 0; n <= 9; n++)
            Add("Num" + n, (ushort)(0x60 + n));
    }

    /// <summary>Key names accepted in a combo, for help text.</summary>
    public static IEnumerable<string> KnownNames => Keys.Keys;

    public static bool TryParse(string text, out IReadOnlyList<ushort> keys, out string? error)
    {
        keys = [];
        error = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Key combo is empty.";
            return false;
        }

        var result = new List<ushort>();
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries))
        {
            if (!TryParseKey(part, out var vk))
            {
                error = part.Length == 0 ? $"'{text}' has an empty key." : $"Unknown key '{part}'.";
                return false;
            }
            if (result.Contains(vk))
            {
                error = $"Key '{part}' appears twice.";
                return false;
            }
            result.Add(vk);
        }

        keys = result;
        return true;
    }

    public static IReadOnlyList<ushort> Parse(string text) =>
        TryParse(text, out var keys, out var error) ? keys : throw new FormatException(error);

    /// <summary>Parses one key: a name such as "Ctrl" or "F5", or a hex virtual-key code such as "0xBA".</summary>
    public static bool TryParseKey(string text, out ushort vk)
    {
        text = text.Trim();
        if (Keys.TryGetValue(text, out vk))
            return true;
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && ushort.TryParse(text.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out vk)
            && vk is > 0 and < 0xFF;
    }

    /// <summary>The display name of a key, or its hex code when it has no name.</summary>
    public static string NameOf(ushort vk) => Names.TryGetValue(vk, out var name) ? name : $"0x{vk:X2}";

    private static void Add(string name, ushort vk)
    {
        Keys[name] = vk;
        Names.TryAdd(vk, name);
    }
}
