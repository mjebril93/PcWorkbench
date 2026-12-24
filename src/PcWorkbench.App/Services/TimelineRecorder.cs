using System.IO;
using System.Net.NetworkInformation;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Services;

/// <summary>
/// Writes one timeline sample per minute while PcWorkbench runs (window or tray). Per-program CPU is the average
/// over the whole minute (CPU time used since the previous sample), so short bursts between samples still count.
/// </summary>
public sealed class TimelineRecorder : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly TimelineStore _store;
    private readonly IHardwareMonitorService _monitor;
    private readonly IProcessService _processes;
    private readonly ISettingsStore _settings;
    private readonly ThermalHistoryStore _cooling;
    private readonly CpuUsageTracker _cpu = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;
    private (long Down, long Up, DateTime At)? _lastNet;
    private bool _primed;
    private DateTime _lastPrune;

    public TimelineRecorder(TimelineStore store, IHardwareMonitorService monitor, IProcessService processes, ISettingsStore settings, ThermalHistoryStore cooling)
    {
        _store = store;
        _monitor = monitor;
        _processes = processes;
        _settings = settings;
        _cooling = cooling;
    }

    public event EventHandler<TimelineSample>? Recorded;

    public void Start()
    {
        // First tick soon (it only primes the CPU counters), then on each minute boundary.
        var now = DateTime.Now;
        var toNextMinute = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond);
        _ = Task.Run(() => Prime());
        _timer = new Timer(_ => _ = TickAsync(), null, toNextMinute, Interval);
    }

    private void Prime()
    {
        try
        {
            _cpu.Update(_processes.Sample(), DateTime.UtcNow.Ticks, Environment.ProcessorCount);
            _lastNet = ReadNet();
            _primed = true;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private async Task TickAsync()
    {
        if (!_settings.Current.TimelineEnabled)
        {
            _primed = false; // after a pause, the next minute starts fresh rather than averaging across the gap
            return;
        }
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            if (!_primed)
            {
                Prime();
                return;
            }
            var sample = await Task.Run(TakeSampleAsync);
            if (sample is null) return;
            _store.Append(sample);
            if (DateTime.Now - _lastPrune > TimeSpan.FromHours(6))
            {
                // Cooling health needs each day summed up before it's deleted (matters after a week or more switched off).
                await Task.Run(() => _cooling.UpdateFrom(_store, DateTime.Today));
                _store.Prune(DateTime.Today);
                _lastPrune = DateTime.Now;
            }
            Recorded?.Invoke(this, sample);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TimelineSample?> TakeSampleAsync()
    {
        // Sensors: reuse a fresh reading if something (alerts, the monitor page) keeps them running,
        // otherwise wake them for a moment.
        var hw = _monitor.Latest;
        if (DateTime.Now - hw.Timestamp > TimeSpan.FromSeconds(8))   // background readings (tray, alerts) arrive every 5 s
        {
            _monitor.Acquire();
            try
            {
                for (int i = 0; i < 8 && DateTime.Now - _monitor.Latest.Timestamp > TimeSpan.FromSeconds(2); i++) await Task.Delay(500);
                hw = _monitor.Latest;
            }
            finally
            {
                _monitor.Release();
            }
        }
        bool sensorsFresh = DateTime.Now - hw.Timestamp < TimeSpan.FromSeconds(10);
        var h = sensorsFresh ? hw.Headline : new HeadlineReadings(null, null, null, null);

        var samples = _processes.Sample();
        var cpuNow = _cpu.Update(samples, DateTime.UtcNow.Ticks, Environment.ProcessorCount);
        var perProgram = samples
            .Where(p => p.Pid > 0)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Cpu: g.Sum(p => cpuNow.GetValueOrDefault(p.Key)), MemMb: g.Sum(p => p.PrivateWorkingSet) / 1048576.0));
        var top = TimelineAnalysis.PickTop(perProgram);

        // Without sensor access (no admin / no driver), total CPU is the sum of all programs.
        float? cpuLoad = h.CpuLoad ?? (float)Math.Min(100, cpuNow.Values.Sum());

        var (total, available) = SystemInfoService.ReadMemory();
        float? ram = total > 0 ? (float)Math.Round((total - available) * 100.0 / total, 1) : null;

        double? down = null, up = null;
        var net = ReadNet();
        if (_lastNet is { } last && net is { } cur && cur.At > last.At)
        {
            double secs = (cur.At - last.At).TotalSeconds;
            down = Math.Round(Math.Max(0, cur.Down - last.Down) / 1024.0 / secs, 1);
            up = Math.Round(Math.Max(0, cur.Up - last.Up) / 1024.0 / secs, 1);
        }
        _lastNet = net;

        return new TimelineSample(
            new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, DateTime.Now.Hour, DateTime.Now.Minute, 0),
            Round(h.CpuTemp), Round(cpuLoad), Round(h.GpuTemp), Round(h.GpuLoad), ram, down, up, top, Round(h.CpuPower), Round(h.GpuPower));
    }

    private static float? Round(float? v) => v is { } f ? MathF.Round(f, 1) : null;

    private static (long Down, long Up, DateTime At)? ReadNet()
    {
        try
        {
            long down = 0, up = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                if (PcWorkbench.Core.Network.NetworkService.IsFilterLayer(nic.Name)) continue; // same traffic counted twice otherwise
                var s = nic.GetIPv4Statistics();
                down += s.BytesReceived;
                up += s.BytesSent;
            }
            return (down, up, DateTime.UtcNow);
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _gate.Dispose();
    }
}
