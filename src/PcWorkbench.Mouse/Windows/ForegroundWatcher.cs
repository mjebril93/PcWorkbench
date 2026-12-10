using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using static PcWorkbench.Mouse.Windows.InputNativeMethods;

namespace PcWorkbench.Mouse.Windows;

/// <summary>
/// Reports the program name (e.g. "chrome") whenever a different app comes to the front.
/// MouseMaster's own windows are skipped. Create on a thread with a message loop (the WPF UI thread).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ForegroundWatcher : IDisposable
{
    private readonly Action<string> _changed;
    private readonly WinEventProc _proc; // kept in a field so the GC can't collect it while Windows holds it
    private IntPtr _hook;

    public ForegroundWatcher(Action<string> changed)
    {
        _changed = changed;
        _proc = OnEvent;
        _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        if (_hook == IntPtr.Zero)
            throw new Win32Exception("Could not watch for app switches.");
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private void OnEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0)
                return;
            using var process = Process.GetProcessById((int)pid);
            _changed(process.ProcessName);
        }
        catch
        {
            // The app may have closed already, or be protected; just skip this switch.
        }
    }
}
