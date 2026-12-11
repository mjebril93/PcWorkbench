using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Controls;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class SensorRow(string id, string name) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] private string _value = "–";
    [ObservableProperty] private string _min = "–";
    [ObservableProperty] private string _max = "–";
}

public sealed record SensorGroup(string Title, ObservableCollection<SensorRow> Rows);

/// <summary>A device's sensor card. Collapsed by default; the ones you open stay open while PcWorkbench runs.</summary>
public partial class DeviceCard(string id, string name, SymbolRegular icon, ObservableCollection<SensorGroup> groups, ISet<string> expanded) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public SymbolRegular Icon { get; } = icon;
    public ObservableCollection<SensorGroup> Groups { get; } = groups;

    [ObservableProperty] private bool _isExpanded = expanded.Contains(id);

    partial void OnIsExpandedChanged(bool value)
    {
        if (value) expanded.Add(Id);
        else expanded.Remove(Id);
    }
}

public partial class HeadlineTile(string title) : ObservableObject
{
    public string Title { get; } = title;
    [ObservableProperty] private string _value = "–";
    [ObservableProperty] private string _range = "";
    [ObservableProperty] private Brush? _valueBrush;
}

public partial class MonitorViewModel : ObservableObject
{
    public const int HistorySeconds = 60;
    private static readonly Color CpuColor = Color.FromRgb(0x4C, 0xC2, 0xFF);
    private static readonly Color GpuColor = Color.FromRgb(0xF7, 0xA3, 0x50);

    private readonly IHardwareMonitorService _monitor;
    private readonly Dictionary<string, SensorRow> _rowsById = [];
    private string _layoutKey = "";
    private bool _active;

    public HeadlineTile CpuTemp { get; } = new("CPU temperature");
    public HeadlineTile CpuLoad { get; } = new("CPU load");
    public HeadlineTile GpuTemp { get; } = new("GPU temperature");
    public HeadlineTile GpuLoad { get; } = new("GPU load");

    public IReadOnlyList<ChartSeries> TempSeries { get; } =
        [new("CPU", CpuColor, HistorySeconds), new("GPU", GpuColor, HistorySeconds)];
    public IReadOnlyList<ChartSeries> LoadSeries { get; } =
        [new("CPU", CpuColor, HistorySeconds), new("GPU", GpuColor, HistorySeconds)];

    public Brush CpuBrush { get; } = new SolidColorBrush(CpuColor);
    public Brush GpuBrush { get; } = new SolidColorBrush(GpuColor);

    public ObservableCollection<DeviceCard> Devices { get; } = [];
    private readonly HashSet<string> _expanded = [];

    [ObservableProperty] private int _chartVersion;
    [ObservableProperty] private bool _isLoading = true;

    public bool ShowDriverWarning => !_monitor.IsLowLevelDriverInstalled;
    public bool ShowAdminWarning => _monitor.IsLowLevelDriverInstalled && !Elevation.IsElevated;

    public MonitorViewModel(IHardwareMonitorService monitor)
    {
        _monitor = monitor;
        _monitor.Updated += (_, snapshot) =>
            Application.Current?.Dispatcher.InvokeAsync(() => { if (_active) Apply(snapshot); });
    }

    public void Activate()
    {
        if (_active) return;
        _active = true;
        _monitor.Acquire();
        if (_monitor.Latest.Devices.Count > 0) Apply(_monitor.Latest);
    }

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _monitor.Release();
    }

    [RelayCommand]
    private void ResetMinMax() => _monitor.ResetMinMax();

    [RelayCommand]
    private static void OpenPawnIoSite() =>
        Process.Start(new ProcessStartInfo("https://pawnio.eu/") { UseShellExecute = true });

    private void Apply(HardwareSnapshot snapshot)
    {
        IsLoading = false;
        var h = snapshot.Headline;
        SetTemp(CpuTemp, h.CpuTemp);
        SetTemp(GpuTemp, h.GpuTemp);
        SetLoad(CpuLoad, h.CpuLoad);
        SetLoad(GpuLoad, h.GpuLoad);

        TempSeries[0].Push(h.CpuTemp); TempSeries[1].Push(h.GpuTemp);
        LoadSeries[0].Push(h.CpuLoad); LoadSeries[1].Push(h.GpuLoad);
        ChartVersion++;

        // Rebuild the card layout only when the set of sensors changes; otherwise update rows in place.
        string key = string.Join('|', snapshot.Devices.SelectMany(d => d.Sensors.Select(s => s.Id)));
        if (key != _layoutKey)
        {
            _layoutKey = key;
            RebuildLayout(snapshot);
        }
        foreach (var device in snapshot.Devices)
        foreach (var s in device.Sensors)
        {
            if (!_rowsById.TryGetValue(s.Id, out var row)) continue;
            row.Value = Format(s.Value, s.Kind);
            row.Min = Format(s.Min, s.Kind);
            row.Max = Format(s.Max, s.Kind);
        }
    }

    private void RebuildLayout(HardwareSnapshot snapshot)
    {
        Devices.Clear();
        _rowsById.Clear();
        foreach (var device in snapshot.Devices.OrderBy(d => d.Kind))
        {
            var groups = new ObservableCollection<SensorGroup>();
            foreach (var byKind in device.Sensors.GroupBy(s => s.Kind).OrderBy(g => g.Key))
            {
                var rows = new ObservableCollection<SensorRow>();
                foreach (var s in byKind)
                {
                    var row = new SensorRow(s.Id, s.Name);
                    _rowsById[s.Id] = row;
                    rows.Add(row);
                }
                groups.Add(new SensorGroup(GroupTitle(byKind.Key), rows));
            }
            Devices.Add(new DeviceCard(device.Id, device.Name, Icon(device.Kind), groups, _expanded));
        }
    }

    private void SetTemp(HeadlineTile tile, float? value)
    {
        tile.Value = value is null ? "n/a" : $"{value:0} °C";
        tile.ValueBrush = value switch
        {
            >= 85 => Resource("SystemFillColorCriticalBrush"),
            >= 70 => Resource("SystemFillColorCautionBrush"),
            _ => Resource("TextFillColorPrimaryBrush"),
        };
    }

    private void SetLoad(HeadlineTile tile, float? value)
    {
        tile.Value = value is null ? "n/a" : $"{value:0} %";
        tile.ValueBrush = Resource("TextFillColorPrimaryBrush");
    }

    private static Brush? Resource(string key) => Application.Current?.TryFindResource(key) as Brush;

    private static string Format(float? value, SensorKind kind)
    {
        if (value is not float v) return "–";
        var c = CultureInfo.CurrentCulture;
        return kind switch
        {
            SensorKind.Temperature => v.ToString("0.0", c) + " °C",
            SensorKind.Load => v.ToString("0", c) + " %",
            SensorKind.Clock => v.ToString("0", c) + " MHz",
            SensorKind.Fan => v.ToString("0", c) + " RPM",
            SensorKind.Power => v.ToString("0.0", c) + " W",
            SensorKind.Voltage => v.ToString("0.000", c) + " V",
            SensorKind.Data => v.ToString("0.0", c) + " GB",
            _ => v.ToString("0.##", c),
        };
    }

    private static string GroupTitle(SensorKind kind) => kind switch
    {
        SensorKind.Temperature => "Temperatures",
        SensorKind.Load => "Load",
        SensorKind.Clock => "Clocks",
        SensorKind.Fan => "Fans",
        SensorKind.Power => "Power",
        SensorKind.Voltage => "Voltages",
        SensorKind.Data => "Data",
        _ => "Other",
    };

    private static SymbolRegular Icon(DeviceKind kind) => kind switch
    {
        DeviceKind.Cpu => SymbolRegular.DeveloperBoard24,
        DeviceKind.Gpu => SymbolRegular.Desktop24,
        DeviceKind.Memory => SymbolRegular.Ram20,
        DeviceKind.Storage => SymbolRegular.Storage24,
        DeviceKind.Motherboard => SymbolRegular.Board24,
        _ => SymbolRegular.Info24,
    };
}
