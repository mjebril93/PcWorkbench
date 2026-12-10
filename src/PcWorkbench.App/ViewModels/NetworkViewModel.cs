using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Controls;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Network;

namespace PcWorkbench.App.ViewModels;

public sealed class AdapterItem(NetAdapter a)
{
    public NetAdapter Adapter { get; } = a;
    public string Name => Adapter.Name;
    public string Description => Adapter.Description;
    public string Header => $"{Adapter.Kind}  ·  {(Adapter.IsUp ? "Connected" : "Not connected")}" + (Adapter.IsUp && Adapter.SpeedBitsPerSecond > 0 ? $"  ·  {NetworkViewModel.Speed(Adapter.SpeedBitsPerSecond)}" : "");
    public bool IsUp => Adapter.IsUp;
    public IReadOnlyList<KeyValuePair<string, string>> Rows { get; } = BuildRows(a);

    private static List<KeyValuePair<string, string>> BuildRows(NetAdapter a)
    {
        var rows = new List<KeyValuePair<string, string>>();
        void Add(string k, IEnumerable<string> v) { var s = string.Join(", ", v); if (s.Length > 0) rows.Add(new(k, s)); }
        Add("IPv4 address", a.IPv4);
        Add("IPv6 address", a.IPv6);
        Add("Gateway", a.Gateways.Select(g => g.Split('%')[0]));
        Add("DNS servers", a.Dns);
        if (a.IPv4.Count > 0) rows.Add(new("Address from", a.Dhcp ? "Router (DHCP)" : "Set manually"));
        Add("MAC address", a.Mac is null ? [] : [a.Mac]);
        return rows;
    }
}

public partial class NetworkViewModel : ObservableObject
{
    private const int HistorySeconds = 60;
    private static readonly Color DownColor = Color.FromRgb(0x4C, 0xA3, 0xF5);
    private static readonly Color UpColor = Color.FromRgb(0xF5, 0x9E, 0x4C);

    private readonly INetworkService _net;
    private readonly IWifiService _wifi;
    private readonly ThroughputTracker _tracker = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _ticks;
    private bool _busy, _loaded;
    private IReadOnlyList<NetAdapter> _adapters = [];

    public NetworkViewModel(INetworkService net, IWifiService wifi)
    {
        _net = net;
        _wifi = wifi;
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public IReadOnlyList<ChartSeries> TrafficSeries { get; } =
        [new("Download", DownColor, HistorySeconds), new("Upload", UpColor, HistorySeconds)];
    public Brush DownBrush { get; } = new SolidColorBrush(DownColor);
    public Brush UpBrush { get; } = new SolidColorBrush(UpColor);
    public ObservableCollection<AdapterItem> Adapters { get; } = [];
    public ObservableCollection<WifiNetwork> Nearby { get; } = [];
    public ObservableCollection<PingResult> Pings { get; } = [];

    [ObservableProperty] private int _chartVersion;
    [ObservableProperty] private double _chartMax = 1;
    [ObservableProperty] private string _downText = "–";
    [ObservableProperty] private string _upText = "–";
    [ObservableProperty] private string _statusTitle = "Checking…";
    [ObservableProperty] private string _statusDetail = "";
    [ObservableProperty] private bool _online;
    [ObservableProperty] private string _activeName = "";
    [ObservableProperty] private string _activeSpeed = "";
    [ObservableProperty] private string _activeAddress = "";
    [ObservableProperty] private string _activeGateway = "";
    [ObservableProperty] private string _activeDns = "";
    [ObservableProperty] private string _routerPing = "…";
    [ObservableProperty] private bool _showVirtual;

    // Wi-Fi
    [ObservableProperty] private bool _hasWifi;
    [ObservableProperty] private WifiConnection? _wifiConnection;
    [ObservableProperty] private string _wifiState = "";
    [ObservableProperty] private string? _wifiProblem;
    [ObservableProperty] private string _wifiSignalText = "";
    [ObservableProperty] private string _wifiDetails = "";
    [ObservableProperty] private bool _wifiWeak;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isPinging;
    [ObservableProperty] private string? _toolMessage;

    partial void OnShowVirtualChanged(bool value) => RebuildAdapters();

    public async Task ActivateAsync()
    {
        _timer.Start();
        if (!_loaded)
        {
            _loaded = true;
            await TickAsync();
            await RefreshWifiAsync(scan: false);
            await PingRouterAsync();
        }
    }

    public void Deactivate() => _timer.Stop();

    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var adapters = await Task.Run(_net.GetAdapters);
            var rates = _tracker.Update(adapters, _clock.Elapsed.TotalSeconds);
            var active = adapters.FirstOrDefault(a => a.IsUp && a.Gateways.Count > 0 && !a.IsVirtual)
                         ?? adapters.FirstOrDefault(a => a.IsUp && a.Gateways.Count > 0);

            // Traffic of the real adapters (virtual switches would double-count VM traffic).
            double down = 0, up = 0;
            bool any = false;
            foreach (var a in adapters.Where(a => !a.IsVirtual))
                if (rates.TryGetValue(a.Id, out var r)) { down += r.DownBytesPerSec; up += r.UpBytesPerSec; any = true; }
            if (any)
            {
                DownText = Rate(down);
                UpText = Rate(up);
                TrafficSeries[0].Push(down * 8 / 1e6);
                TrafficSeries[1].Push(up * 8 / 1e6);
                double peak = TrafficSeries.SelectMany(s => s.Values).Max(v => v ?? 0);
                ChartMax = NiceCeiling(Math.Max(1, peak));
                ChartVersion++;
            }

            if (active is not null)
            {
                ActiveName = $"{active.Name}  ·  {active.Description}";
                ActiveSpeed = active.SpeedBitsPerSecond > 0 ? Speed(active.SpeedBitsPerSecond) + " link" : "";
                ActiveAddress = string.Join(", ", active.IPv4.DefaultIfEmpty(active.IPv6.FirstOrDefault() ?? ""));
                ActiveGateway = active.Gateways.FirstOrDefault(g => g.Contains('.')) ?? active.Gateways[0].Split('%')[0];
                ActiveDns = string.Join(", ", active.Dns);
            }

            // Windows' own internet check, every 5 s.
            if (_ticks++ % 5 == 0)
            {
                bool? internet = await Task.Run(_net.IsConnectedToInternet);
                Online = internet == true;
                StatusTitle = active is null ? "Not connected" : internet switch
                {
                    true => $"Connected to the internet",
                    false => "Connected, but no internet",
                    null => "Connected",
                };
                StatusDetail = active is null ? "No network adapter has a connection." : $"via {active.Kind}" + (internet == false ? ". Windows can reach your network but not the internet." : "");
            }

            bool changed = adapters.Count != _adapters.Count || adapters.Zip(_adapters).Any(p =>
                p.First.Id != p.Second.Id || p.First.IsUp != p.Second.IsUp || !p.First.IPv4.SequenceEqual(p.Second.IPv4));
            _adapters = adapters;
            if (changed) RebuildAdapters();
        }
        finally
        {
            _busy = false;
        }
    }

    private void RebuildAdapters()
    {
        Adapters.Clear();
        foreach (var a in _adapters.Where(a => ShowVirtual || !a.IsVirtual)) Adapters.Add(new AdapterItem(a));
    }

    [RelayCommand]
    private Task ScanAsync() => RefreshWifiAsync(scan: true);

    private async Task RefreshWifiAsync(bool scan)
    {
        IsScanning = true;
        try
        {
            var status = await Task.Run(() => _wifi.GetStatus(scan));
            HasWifi = status.HasAdapter;
            WifiState = status.State ?? "";
            WifiProblem = status.Problem;
            WifiConnection = status.Connection;
            if (status.Connection is { } c)
            {
                WifiSignalText = $"{c.SignalPercent}%" + (c.RssiDbm is { } d ? $"  ({d} dBm)" : "") + "  ·  " + SignalWord(c.SignalPercent);
                WifiDetails = string.Join("  ·  ", new[]
                {
                    c.Band is null ? null : c.Band + (c.Channel is { } ch ? $", channel {ch}" : ""),
                    c.Standard,
                    c.Security,
                    $"{c.RxMbps:0} / {c.TxMbps:0} Mbps (receive / send)",
                }.Where(s => s is not null));
                WifiWeak = Wifi.IsWeak(c.Security);
            }
            Nearby.Clear();
            foreach (var n in status.Nearby) Nearby.Add(n);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private async Task PingRouterAsync()
    {
        var gw = _adapters.FirstOrDefault(a => a.IsUp && !a.IsVirtual && a.Gateways.Count > 0)?.Gateways.FirstOrDefault(g => g.Contains('.'));
        if (gw is null) { RouterPing = "–"; return; }
        var r = (await _net.PingAsync([(gw, "Router")]))[0];
        RouterPing = r.Ms is { } ms ? $"{ms} ms" : r.Error ?? "No reply";
    }

    /// <summary>User-triggered: pings the router plus two public DNS servers (Cloudflare, Google).</summary>
    [RelayCommand]
    private async Task TestLatencyAsync()
    {
        IsPinging = true;
        try
        {
            var targets = new List<(string, string)>();
            var gw = _adapters.FirstOrDefault(a => a.IsUp && !a.IsVirtual && a.Gateways.Count > 0)?.Gateways.FirstOrDefault(g => g.Contains('.'));
            if (gw is not null) targets.Add((gw, "Your router"));
            targets.Add(("1.1.1.1", "Cloudflare DNS"));
            targets.Add(("8.8.8.8", "Google DNS"));
            var results = await _net.PingAsync(targets);
            Pings.Clear();
            foreach (var r in results) Pings.Add(r);
            if (results.FirstOrDefault(r => r.Label == "Your router") is { Ms: { } ms }) RouterPing = $"{ms} ms";
        }
        finally
        {
            IsPinging = false;
        }
    }

    [RelayCommand]
    private async Task FlushDnsAsync()
    {
        bool ok = await Task.Run(_net.FlushDns);
        ToolMessage = ok ? "DNS cache cleared. Websites will be looked up fresh." : "Couldn't clear the DNS cache.";
    }

    [RelayCommand]
    private static void OpenWindowsNetworkSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:network") { UseShellExecute = true });

    private static string SignalWord(int q) => q switch { >= 80 => "Excellent", >= 60 => "Good", >= 40 => "Fair", _ => "Weak" };

    public static string Speed(long bitsPerSecond) => bitsPerSecond >= 1_000_000_000
        ? $"{bitsPerSecond / 1e9:0.#} Gbps"
        : $"{bitsPerSecond / 1e6:0} Mbps";

    private static string Rate(double bytesPerSec)
    {
        double mbit = bytesPerSec * 8 / 1e6;
        return mbit >= 1 ? $"{mbit:0.0} Mbps" : $"{bytesPerSec * 8 / 1e3:0} kbps";
    }

    private static double NiceCeiling(double v)
    {
        double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
        foreach (var m in new[] { 1, 2, 5, 10 }) if (v <= m * mag) return m * mag;
        return 10 * mag;
    }
}
