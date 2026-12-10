using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PcWorkbench.Mouse.Input;
using static PcWorkbench.Mouse.Windows.InputNativeMethods;

namespace PcWorkbench.Mouse.Windows;

/// <summary>
/// Watches middle and side button presses system-wide. Must be created on a thread with a message loop
/// (e.g. the WPF UI thread). The handler must be quick: Windows drops hooks that are slow to answer.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LowLevelMouseHook : IDisposable
{
    /// <summary>Return true to block the original event.</summary>
    public delegate bool ButtonHandler(MouseButton button, bool isDown);

    private readonly ButtonHandler _handler;
    private readonly LowLevelHookProc _proc; // kept in a field so the GC can't collect it while Windows holds it
    private IntPtr _hook;

    public LowLevelMouseHook(ButtonHandler handler)
    {
        _handler = handler;
        _proc = HookProc;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not install the mouse hook.");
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
        if (nCode >= 0 && TryRead(wParam, lParam, out var button, out var isDown))
        {
            try
            {
                if (_handler(button, isDown))
                    return 1; // block the original event
            }
            catch
            {
                // Never let an exception escape into Windows; fall through so the click still works.
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool TryRead(IntPtr wParam, IntPtr lParam, out MouseButton button, out bool isDown)
    {
        button = default;
        isDown = false;
        var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);

        // Ignore input we sent ourselves, so a remapped click isn't remapped again.
        if ((info.Flags & LLMHF_INJECTED) != 0)
            return false;

        switch ((int)wParam)
        {
            case WM_MBUTTONDOWN or WM_MBUTTONUP:
                button = MouseButton.Middle;
                isDown = (int)wParam == WM_MBUTTONDOWN;
                return true;
            case WM_XBUTTONDOWN or WM_XBUTTONUP:
                var x = (ushort)(info.MouseData >> 16);
                if (x != XBUTTON1 && x != XBUTTON2)
                    return false;
                button = x == XBUTTON1 ? MouseButton.Back : MouseButton.Forward;
                isDown = (int)wParam == WM_XBUTTONDOWN;
                return true;
            default:
                return false;
        }
    }
}
