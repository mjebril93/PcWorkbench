using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace PcWorkbench.Core.Games;

/// <summary>
/// Measures a game's frames per second the way PresentMon does: Windows' graphics tracing reports each frame a program
/// hands to the screen (DXGI for DirectX 10–12, D3D9 for older games). Needs administrator rights; read-only.
/// Vulkan and OpenGL games that don't go through DXGI aren't seen.
/// </summary>
public sealed class FrameMonitor : IDisposable
{
    private static readonly Guid Dxgi = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3D9 = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private const int DxgiPresentStart = 42, D3D9PresentStart = 1;

    private readonly string _sessionName;
    private readonly Lock _lock = new();
    private TraceEventSession? _session;
    private int _pid;
    private double _lastMs = -1;
    private int _framesInWindow;
    private DateTime _windowStart = DateTime.UtcNow;

    public FrameMonitor(string sessionName = "PcWorkbench-Frames") => _sessionName = sessionName;

    public FrameStats Stats { get; private set; } = new();
    public string? Error { get; private set; }

    /// <summary>Starts counting frames of process <paramref name="pid"/>. False when not elevated or tracing isn't available.</summary>
    public bool Start(int pid)
    {
        Stop();
        lock (_lock)
        {
            _pid = pid;
            Stats = new FrameStats();
            _lastMs = -1;
            _framesInWindow = 0;
            _windowStart = DateTime.UtcNow;
        }
        try
        {
            var session = new TraceEventSession(_sessionName) { StopOnDispose = true };
            session.EnableProvider(Dxgi, TraceEventLevel.Informational, ulong.MaxValue);
            session.EnableProvider(D3D9, TraceEventLevel.Informational, ulong.MaxValue);
            session.Source.AllEvents += OnEvent;
            _session = session;
            new Thread(() =>
            {
                try { session.Source.Process(); }
                catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { Error = e.Message; }
            }) { IsBackground = true, Name = "PcWorkbench frame tracing" }.Start();
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Error = e.Message;
            Stop();
            return false;
        }
    }

    private void OnEvent(TraceEvent e)
    {
        bool present = (e.ProviderGuid == Dxgi && (int)e.ID == DxgiPresentStart) || (e.ProviderGuid == D3D9 && (int)e.ID == D3D9PresentStart);
        if (!present) return;
        lock (_lock)
        {
            if (e.ProcessID != _pid) return;
            double now = e.TimeStampRelativeMSec;
            if (_lastMs >= 0) Stats.Add(now - _lastMs);
            _lastMs = now;
            _framesInWindow++;
        }
    }

    /// <summary>Frames per second since the last call (null when no frames were seen, e.g. the game is minimised).</summary>
    public double? TakeFps()
    {
        lock (_lock)
        {
            var now = DateTime.UtcNow;
            double secs = (now - _windowStart).TotalSeconds;
            int frames = _framesInWindow;
            _framesInWindow = 0;
            _windowStart = now;
            return frames == 0 || secs <= 0 ? null : Math.Round(frames / secs, 1);
        }
    }

    public void Stop()
    {
        try { _session?.Dispose(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _session = null;
    }

    public void Dispose() => Stop();
}
