using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static PcWorkbench.Mouse.Windows.InputNativeMethods;

namespace PcWorkbench.Mouse.Windows;

/// <summary>
/// Watches key presses system-wide. Used only while recording a macro: create it when recording starts
/// and dispose it when recording stops. It never blocks keys and never stores anything itself.
/// Must be created on a thread with a message loop (e.g. the WPF UI thread).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LowLevelKeyboardHook : IDisposable
{
    public delegate void KeyHandler(ushort vk, bool isDown, uint timeMs);

    private readonly KeyHandler _handler;
    private readonly LowLevelHookProc _proc; // kept in a field so the GC can't collect it while Windows holds it
    private IntPtr _hook;

    public LowLevelKeyboardHook(KeyHandler handler)
    {
        _handler = handler;
        _proc = HookProc;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the keyboard hook.");
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            var message = (int)wParam;
            var isDown = message is WM_KEYDOWN or WM_SYSKEYDOWN;
            var isUp = message is WM_KEYUP or WM_SYSKEYUP;
            if ((isDown || isUp) && (info.Flags & LLKHF_INJECTED) == 0 && info.VkCode is > 0 and < 0xFF)
            {
                try
                {
                    _handler((ushort)info.VkCode, isDown, info.Time);
                }
                catch
                {
                    // Never let an exception escape into Windows.
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }
}
