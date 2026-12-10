using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

public sealed record DriveItem(string Name, string Detail, double UsedPercent, bool IsLow);

public partial class DashboardViewModel : ObservableObject
{
    private readonly ISystemInfoService _systemInfo;
    private readonly IHardwareMonitorService _monitor;
    private bool _active;
    private readonly DispatcherTimer _timer;
    private SystemSnapshot? _snapshot;
    private bool _refreshing;

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private string _machineName = "";
    [ObservableProperty] private string _osName = "";
    [ObservableProperty] private string _osVersion = "";
    [ObservableProperty] private string _uptime = "";
    [ObservableProperty] private string _cpuName = "";
    [ObservableProperty] private string _cpuDetail = "";
    [ObservableProperty] private string _gpuNames = "";
    [ObservableProperty] private string _motherboard = "";
    [ObservableProperty] private string _bios = "";
    [ObservableProperty] private string _memoryDetail = "";
    [ObservableProperty] private double _memoryUsedPercent;
    [ObservableProperty] private string _cpuTemp = "…";
    [ObservableProperty] private string _gpuTemp = "…";
    [ObservableProperty] private string _loads = "";

    public ObservableCollection<DriveItem> Drives { get; } = [];

    public DashboardViewModel(ISystemInfoService systemInfo, IHardwareMonitorService monitor)
    {
        _systemInfo = systemInfo;
        _monitor = monitor;
        _monitor.Updated += (_, s) => Application.Current?.Dispatcher.InvokeAsync(() => { if (_active) ApplyTemps(s.Headline); });
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    /// <summary>Called when the page is shown. Loads once, then refreshes live values while visible.</summary>
    public async Task ActivateAsync()
    {
        if (!_active)
        {
            _active = true;
            _monitor.Acquire();
        }
        if (_snapshot is null)
        {
            _snapshot = await Task.Run(_systemInfo.GetSnapshot);
            Apply(_snapshot);
            IsLoading = false;
        }
        _timer.Start();
    }

    public void Deactivate()
    {
        _timer.Stop();
        if (!_active) return;
        _active = false;
        _monitor.Release();
    }

    private void ApplyTemps(HeadlineReadings h)
    {
        CpuTemp = h.CpuTemp is float c ? $"{c:0} °C" : "n/a";
        GpuTemp = h.GpuTemp is float g ? $"{g:0} °C" : "n/a";
        Loads = $"Load: CPU {(h.CpuLoad is float cl ? $"{cl:0}%" : "n/a")} · GPU {(h.GpuLoad is float gl ? $"{gl:0}%" : "n/a")}";
    }

    private async Task RefreshAsync()
    {
        if (_snapshot is null || _refreshing) return;
        _refreshing = true;
        try
        {
            var previous = _snapshot;
            _snapshot = await Task.Run(() => _systemInfo.Refresh(previous));
            Apply(_snapshot);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void Apply(SystemSnapshot s)
    {
        MachineName = s.MachineName;
        OsName = s.OsName;
        OsVersion = s.OsVersion;
        Uptime = FormatUptime(s.Uptime);
        CpuName = s.CpuName;
        CpuDetail = $"{s.CpuCores} cores · {s.CpuThreads} threads";
        GpuNames = s.Gpus.Count == 0 ? "Unknown" : string.Join(Environment.NewLine, s.Gpus);
        Motherboard = s.Motherboard;
        Bios = s.Bios;
        MemoryUsedPercent = s.MemoryUsedPercent;
        MemoryDetail = $"{ByteSize.Format(s.UsedMemoryBytes)} of {ByteSize.Format(s.TotalMemoryBytes)} used ({s.MemoryUsedPercent:0}%)";

        Drives.Clear();
        foreach (var d in s.Drives)
        {
            string label = string.IsNullOrWhiteSpace(d.Label) ? "Local Disk" : d.Label;
            Drives.Add(new DriveItem(
                $"{label} ({d.Name})",
                $"{ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)} · {d.FileSystem}",
                d.UsedPercent,
                IsLow: d.UsedPercent >= 90));
        }
    }

    private static string FormatUptime(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h {t.Minutes}m" : $"{t.Hours}h {t.Minutes}m";
}
