using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using PcWorkbench.Mouse.Input;

namespace PcWorkbench.App.Mouse;

/// <summary>One system-wide hotkey, delivered to a window's message loop (works while the window is hidden).</summary>
public sealed class GlobalHotkey : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int Id = 0x4D4D;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly HwndSource _source;
    private readonly Action _pressed;
    private bool _registered;

    /// <summary>Creates a hidden message-only window on the calling (UI) thread to receive the hotkey.</summary>
    public GlobalHotkey(Action pressed)
    {
        _pressed = pressed;
        _source = new HwndSource(new HwndSourceParameters("PcWorkbench.MouseHotkey") { ParentWindow = new IntPtr(-3), WindowStyle = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>Registers the hotkey, replacing any previous one. Null turns it off.</summary>
    public void Set(Hotkey? hotkey)
    {
        Unregister();
        if (hotkey is null)
            return;
        if (!RegisterHotKey(_source.Handle, Id, hotkey.Modifiers | MOD_NOREPEAT, hotkey.Key))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "That hotkey is already used by another app.");
        _registered = true;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }

    private void Unregister()
    {
        if (_registered)
        {
            UnregisterHotKey(_source.Handle, Id);
            _registered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && (int)wParam == Id)
        {
            _pressed();
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
