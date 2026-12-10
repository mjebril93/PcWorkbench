namespace PcWorkbench.Mouse.Input;

/// <summary>A global hotkey: modifier flags as RegisterHotKey expects them, plus one key.</summary>
public sealed record Hotkey(uint Modifiers, ushort Key)
{
    public const uint ModAlt = 0x1;
    public const uint ModControl = 0x2;
    public const uint ModShift = 0x4;
    public const uint ModWin = 0x8;

    /// <summary>Parses e.g. "Ctrl+Alt+P": at least one of Ctrl, Alt, Shift, Win, and exactly one other key.</summary>
    public static bool TryParse(string text, out Hotkey? hotkey, out string? error)
    {
        hotkey = null;
        if (!KeyCombo.TryParse(text, out var keys, out error))
            return false;

        uint modifiers = 0;
        ushort? key = null;
        foreach (var vk in keys)
        {
            var modifier = vk switch
            {
                0x11 or 0xA2 or 0xA3 => ModControl,
                0x12 or 0xA4 or 0xA5 => ModAlt,
                0x10 or 0xA0 or 0xA1 => ModShift,
                0x5B or 0x5C => ModWin,
                _ => 0u,
            };
            if (modifier != 0)
            {
                modifiers |= modifier;
            }
            else if (key is null)
            {
                key = vk;
            }
            else
            {
                error = "A hotkey can have only one key besides Ctrl, Alt, Shift and Win.";
                return false;
            }
        }

        if (key is null)
        {
            error = "A hotkey needs a key besides Ctrl, Alt, Shift and Win, e.g. Ctrl+Alt+P.";
            return false;
        }
        if (modifiers == 0)
        {
            error = "A hotkey needs at least one of Ctrl, Alt, Shift or Win, so it doesn't block normal typing.";
            return false;
        }

        hotkey = new Hotkey(modifiers, key.Value);
        return true;
    }
}
