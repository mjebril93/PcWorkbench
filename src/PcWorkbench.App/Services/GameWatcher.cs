using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Services;

/// <summary>
/// Notices when a game starts, records temperatures, clocks, loads, FPS (as administrator) and background programs every
/// two seconds while it runs, and when it closes saves a report and (for sessions over 5 minutes) shows a notification.
/// Read-only: it never changes anything about the game or the PC.
/// </summary>
public sealed class GameWatcher : IDisposable
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MinToKeep = TimeSpan.FromMinutes(2), MinToNotify = TimeSpan.FromMinutes(5);

    private readonly IProcessService _processes;
    private readonly IHardwareMonitorService _monitor;
    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly EnergyRecorder _energy;
    private readonly GameDetector _detector = new();
    private readonly CpuUsageTracker _cpu = new();
    private GameCatalog _catalog = new([], []);
    private DateTime _catalogAt;
    private Timer? _timer;
    private int _busy;
    private SensorUse _sensorUse;
    private uint _frontPid;
    private string? _frontPath;
    private Session? _session;

    private sealed class Session
    {
        public required GameStart Start;
        public required (int, long) Key;
        public required string Name;
        public readonly List<GameSample> Samples = [];
        public FrameMonitor? Frames;
        public double EnergyWh;
    }

    public GameWatcher(IProcessService processes, IHardwareMonitorService monitor, ISettingsStore settings, TrayService tray,
        EnergyRecorder energy, GameReportStore store)
    {
        _processes = processes;
        _monitor = monitor;
        _settings = settings;
        _tray = tray;
        _energy = energy;
        Store = store;
    }

    public GameReportStore Store { get; }

    /// <summary>The game being recorded now, or null.</summary>
    public string? NowPlaying => _session?.Name;
    public DateTime? PlayingSince => _session?.Samples.FirstOrDefault()?.Time;
    public bool MeasuringFps => _session?.Frames is not null;
    public int KnownGames => _catalog.Count;

    public event EventHandler? StateChanged;
    public event EventHandler<string>? ShowRequested;

    public void Start()
    {
        _ = Task.Run(RefreshCatalog);
        _timer = new Timer(_ => OnTick(), null, TimeSpan.FromSeconds(10), Tick);
    }

    public void RefreshCatalog()
    {
        _catalog = GameCatalog.Load(_settings.Current.GameFolders);
        _catalogAt = DateTime.Now;
    }

    public GameCatalog.Verdict Decide(string path)
    {
        var s = _settings.Current;
        return _catalog.Decide(path, s.GamesIncluded, s.GamesExcluded);
    }

    private void OnTick()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            if (DateTime.Now - _catalogAt > TimeSpan.FromMinutes(30)) RefreshCatalog();
            if (_session is not null) Record(_session);
            else if (_settings.Current.GameReportsEnabled) Watch();
            // Full speed while recording a game; while only deciding whether something is a game, the slower background speed.
            HoldSensors(_session is not null ? SensorUse.Recording : _detector.Watching ? SensorUse.Watching : SensorUse.None);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        finally
        {
            _busy = 0;
        }
    }

    private void Watch()
    {
        var front = Foreground();
        var hw = _monitor.Latest;
        float? gpuLoad = DateTime.Now - hw.Timestamp < TimeSpan.FromSeconds(12) ? hw.Headline.GpuLoad : null;   // background readings come every 5 s
        if (_detector.Observe(DateTime.Now, front, Decide, gpuLoad) is not { } start) return;

        var proc = _processes.Sample().FirstOrDefault(p => p.Pid == start.Pid);
        if (proc is null) return;
        var session = new Session { Start = start, Key = proc.Key, Name = GameChoices.ForProgram(_settings.Current.GameNames, start.Path) ?? GameCatalog.FriendlyName(start.Path) };
        if (Elevation.IsElevated)
        {
            var frames = new FrameMonitor("PcWorkbench-Frames" + App.InstanceSuffix);
            if (frames.Start(start.Pid)) session.Frames = frames;
            else frames.Dispose();
        }
        _cpu.Update(_processes.Sample(), DateTime.UtcNow.Ticks, Environment.ProcessorCount);   // prime per-program CPU
        _session = session;
        Raise();
    }

    private void Record(Session s)
    {
        var all = _processes.Sample();
        if (!all.Any(p => p.Key == s.Key))
        {
            Finish(s);
            return;
        }
        var cpuNow = _cpu.Update(all, DateTime.UtcNow.Ticks, Environment.ProcessorCount);
        string gameExe = Path.GetFileName(s.Start.Path);
        var background = all
            .Where(p => p.Pid > 4 && !p.Name.Equals(gameExe, StringComparison.OrdinalIgnoreCase) && !p.Name.Equals("Idle", StringComparison.OrdinalIgnoreCase))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new BackgroundApp(g.Key, Math.Round(g.Sum(p => cpuNow.GetValueOrDefault(p.Key)), 1)))
            .Where(b => b.Cpu >= 0.5).OrderByDescending(b => b.Cpu).Take(5).ToList();

        var hw = _monitor.Latest;
        bool fresh = DateTime.Now - hw.Timestamp < TimeSpan.FromSeconds(5);
        var h = fresh ? hw.Headline : new HeadlineReadings(null, null, null, null);
        var (cpuClock, gpuClock) = fresh ? GameSensors.Clocks(hw) : (null, null);
        float? cpuLoad = h.CpuLoad ?? (float)Math.Min(100, cpuNow.Values.Sum());
        var sample = new GameSample(DateTime.Now, h.CpuTemp, h.GpuTemp, cpuLoad, h.GpuLoad, cpuClock, gpuClock, h.CpuPower, h.GpuPower,
            s.Frames?.TakeFps(), background);

        if (s.Samples.Count > 0)
        {
            double hours = Math.Min(10, (sample.Time - s.Samples[^1].Time).TotalSeconds) / 3600;
            var asMinute = new TimelineSample(sample.Time, h.CpuTemp, cpuLoad, h.GpuTemp, h.GpuLoad, null, null, null, [], h.CpuPower, h.GpuPower);
            s.EnergyWh += EnergyModel.Minute(asMinute, _energy.Setup).Watts * hours;
        }
        s.Samples.Add(sample);
    }

    private void Finish(Session s)
    {
        _session = null;
        s.Frames?.Stop();
        Raise();
        if (s.Samples.Count < 2 || s.Samples[^1].Time - s.Samples[0].Time < MinToKeep) return;

        var report = GameReportBuilder.Build(s.Name, s.Start.Path, s.Start.Auto, s.Samples, s.Frames?.Stats is { Frames: >= 10 } f ? f : null,
            s.EnergyWh, _energy.Price, _energy.Currency);
        report.GraphicsDriver = GamePc.GraphicsDriver();
        report.WindowsBuild = GamePc.WindowsBuild;
        var trend = Trend(report);
        Store.Add(report);
        if (report.Duration < MinToNotify || !_settings.Current.GameReportNotify) return;
        Application.Current?.Dispatcher.BeginInvoke(() =>
            _tray.Notify(report.Name, GameReportBuilder.Headline(report) + "." + (trend is { Lines.Count: > 0 } ? " " + trend.Lines[0] : "") + "\nClick for the full report.", warning: report.Throttled,
                () => ShowRequested?.Invoke(this, report.Id)));
    }

    /// <summary>How a session compares with the same program's earlier ones.</summary>
    public GameTrend? Trend(GameReport report) =>
        GameTrends.Compare(report, Store.All.Where(r => r.Path.Equals(report.Path, StringComparison.OrdinalIgnoreCase)));

    private enum SensorUse { None, Watching, Recording }

    private void HoldSensors(SensorUse use)
    {
        if (use == _sensorUse) return;
        if (_sensorUse == SensorUse.Recording) _monitor.Release();
        if (_sensorUse == SensorUse.Watching) _monitor.ReleaseBackground();
        if (use == SensorUse.Recording) _monitor.Acquire();
        if (use == SensorUse.Watching) _monitor.AcquireBackground();
        _sensorUse = use;
    }

    private void Raise() => Application.Current?.Dispatcher.BeginInvoke(() => StateChanged?.Invoke(this, EventArgs.Empty));

    // ---- the window in front

    private ForegroundApp? Foreground()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return null;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        string? path = pid == _frontPid && _frontPath is not null ? _frontPath : _processes.GetImagePath((int)pid);
        (_frontPid, _frontPath) = (pid, path);
        if (path is null) return null;
        return new ForegroundApp((int)pid, path, IsFullScreen(hwnd));
    }

    private static bool IsFullScreen(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out var r)) return false;
        IntPtr monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return false;
        var m = info.rcMonitor;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
    }

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    public void Dispose()
    {
        _timer?.Dispose();
        if (_session is { } s) Finish(s);   // closing PcWorkbench mid-game still keeps what was recorded
        HoldSensors(SensorUse.None);
    }
}
