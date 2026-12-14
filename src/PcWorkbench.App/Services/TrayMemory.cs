using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows;

namespace PcWorkbench.App.Services;

/// <summary>
/// Gives memory back while PcWorkbench only sits in the tray. Opening pages loads a lot (page layouts, drawing
/// resources, code), and Windows keeps all of it counted against the app even when the window is closed. 30 seconds
/// after the window is hidden (and every 10 minutes while it stays hidden) .NET tidies up thoroughly and Windows is
/// told it may take back the memory PcWorkbench isn't using right now; anything needed again comes back quickly.
/// </summary>
public sealed class TrayMemory : IDisposable
{
    private static readonly TimeSpan AfterHide = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WhileHidden = TimeSpan.FromMinutes(10);

    private readonly Timer _timer;
    private Window? _window;

    public TrayMemory() => _timer = new Timer(_ => Trim(), null, Timeout.Infinite, Timeout.Infinite);

    /// <summary>Starts watching the main window. Starting in the tray counts as hidden.</summary>
    public void Watch(Window window)
    {
        _window = window;
        window.IsVisibleChanged += (_, _) => Schedule(window.IsVisible);
        Schedule(window.IsVisible);
    }

    private void Schedule(bool visible)
    {
        if (visible) _timer.Change(Timeout.Infinite, Timeout.Infinite);
        else _timer.Change(AfterHide, WhileHidden);
    }

    private void Trim()
    {
        // Only while hidden: the timer may fire just as the window is being opened.
        if (_window?.Dispatcher.Invoke(() => _window.IsVisible) != false) return;
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), -1, -1);
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);

    public void Dispose() => _timer.Dispose();
}
