using System.Diagnostics;
using System.IO;
using System.Net;
using PcWorkbench.Core.Connections;
using PcWorkbench.Core.Processes;

namespace PcWorkbench.App.Services;

/// <summary>
/// Who's my PC talking to: reads open connections, puts names and countries on them, and (as administrator) counts
/// traffic from the moment the page is first opened until PcWorkbench exits. Read-only, apart from Block/Unblock.
/// </summary>
public sealed class ConnectionService : IDisposable
{
    private readonly IProcessService _processes;
    private readonly HostNames _names = new();
    private readonly PlaceHistory _history;
    private readonly Dictionary<int, (DateTime Start, ProcessIdentity Who)> _who = new();
    private TrafficMonitor? _traffic;

    public ConnectionService(IProcessService processes)
    {
        _processes = processes;
        string folder = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench");
        _history = new PlaceHistory(Path.Combine(folder, "connection-places.json"));
    }

    public bool IsCounting => _traffic?.IsRunning == true;
    public DateTime? CountingSince => IsCounting ? _traffic!.Counter.Since : null;

    /// <summary>Starts counting traffic (administrator only); harmless to call again.</summary>
    public void StartCounting()
    {
        if (_traffic is not null || !PcWorkbench.Core.SystemInfo.Elevation.IsElevated) return;
        _traffic = new TrafficMonitor("PcWorkbench-Network" + App.InstanceSuffix);
        if (!_traffic.Start())
        {
            _traffic.Dispose();
            _traffic = null;
        }
    }

    private readonly Lock _lock = new();

    private (DateTime At, IReadOnlyList<AppActivity> Apps) _last = (DateTime.MinValue, []);

    public IReadOnlyList<AppActivity> Read()
    {
        lock (_lock)
        {
            var apps = ReadLocked();
            _last = (DateTime.UtcNow, apps);
            return apps;
        }
    }

    /// <summary>The last reading if it's under 3 seconds old (the command bar asks on every key press).</summary>
    public IReadOnlyList<AppActivity> ReadRecent()
    {
        lock (_lock) return DateTime.UtcNow - _last.At < TimeSpan.FromSeconds(3) ? _last.Apps : Read();
    }

    private IReadOnlyList<AppActivity> ReadLocked()
    {
        var conns = ConnectionTable.Read();
        try { _names.RefreshFromDnsCache(); }
        catch (Exception e) when (e is System.Management.ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }

        var traffic = _traffic?.Counter.Snapshot() ?? [];
        var apps = ConnectionActivity.Build(conns, traffic, Identify, Name, Country, _history);
        foreach (var ip in apps.SelectMany(a => a.Places).Where(p => !p.IsLocal && p.Domain is null).SelectMany(p => p.Addresses))
            _names.LookupInBackground(ip);
        _history.Save();
        return apps;
    }

    private string? Name(IPAddress ip) => _names.Get(ip);

    private static string? Country(IPAddress ip) => ConnectionTable.IsLocal(ip) ? null : IpCountryDb.BuiltIn.Lookup(ip);

    /// <summary>Name and exe path of a process, remembered while the same process lives.</summary>
    private ProcessIdentity? Identify(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            DateTime start;
            try { start = p.StartTime; } catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { start = default; }
            if (_who.TryGetValue(pid, out var known) && known.Start == start) return known.Who;
            var who = new ProcessIdentity(p.ProcessName + ".exe", _processes.GetImagePath(pid));
            _who[pid] = (start, who);
            return who;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return _who.TryGetValue(pid, out var known) ? known.Who : null;
        }
    }

    public void Dispose()
    {
        _traffic?.Dispose();
        _history.Save();
    }
}
