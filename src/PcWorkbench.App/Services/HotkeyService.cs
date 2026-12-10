using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace PcWorkbench.App.Services;

/// <summary>One system-wide shortcut (RegisterHotKey), delivered to a hidden message-only window.</summary>
public sealed class HotkeyService : IDisposable
{
    public static readonly string[] Choices = ["Alt+Shift+Space", "Alt+Space", "Ctrl+Alt+Space", "Ctrl+Shift+Space", "Ctrl+Alt+K", "Ctrl+Shift+K", "Off"];

    private const int Id = 0x5057; // "PW"
    private const int WmHotkey = 0x0312;
    private HwndSource? _source;
    private bool _registered;

    public event EventHandler? Pressed;

    /// <summary>The shortcut currently active, or null.</summary>
    public string? Active { get; private set; }

    /// <returns>Null on success (or "Off"), otherwise why it failed.</returns>
    public string? Register(string spec)
    {
        Unregister();
        if (spec.Equals("Off", StringComparison.OrdinalIgnoreCase)) return null;
        if (!TryParse(spec, out uint mods, out uint vk)) return $"\"{spec}\" isn't a shortcut PcWorkbench understands.";

        _source ??= new HwndSource(new HwndSourceParameters("PcWorkbench.Hotkey") { ParentWindow = new IntPtr(-3) }); // HWND_MESSAGE
        _source.AddHook(Hook);
        if (!RegisterHotKey(_source.Handle, Id, mods | 0x4000 /* MOD_NOREPEAT */, vk))
            return $"{spec} is already used by another app. Pick a different shortcut.";
        _registered = true;
        Active = spec;
        return null;
    }

    public static bool TryParse(string spec, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        foreach (var part in spec.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= 0x2; break;
                case "alt": modifiers |= 0x1; break;
                case "shift": modifiers |= 0x4; break;
                case "win": modifiers |= 0x8; break;
                default:
                    if (Enum.TryParse<Key>(part, true, out var key)) vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                    else return false;
                    break;
            }
        }
        return modifiers != 0 && vk != 0;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == Id)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        return IntPtr.Zero;
    }

    private void Unregister()
    {
        if (_source is not null)
        {
            if (_registered) UnregisterHotKey(_source.Handle, Id);
            _source.RemoveHook(Hook);
        }
        _registered = false;
        Active = null;
    }

    public void Dispose()
    {
        Unregister();
        _source?.Dispose();
        _source = null;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
