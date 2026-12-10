namespace PcWorkbench.Core.Network;

public sealed record NetAdapter(
    string Id,
    string Name,
    string Description,
    string Kind,
    bool IsUp,
    long SpeedBitsPerSecond,
    string? Mac,
    IReadOnlyList<string> IPv4,
    IReadOnlyList<string> IPv6,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> Dns,
    bool Dhcp,
    bool IsVirtual,
    long BytesReceived,
    long BytesSent);

public sealed record Throughput(double DownBytesPerSec, double UpBytesPerSec);

public sealed record WifiConnection(
    string InterfaceName,
    string Ssid,
    string? Bssid,
    int SignalPercent,
    int? RssiDbm,
    int? Channel,
    string? Band,
    string? Standard,
    double RxMbps,
    double TxMbps,
    string Security,
    string? Profile);

public sealed record WifiNetwork(
    string Ssid,
    int SignalPercent,
    int? RssiDbm,
    int? Channel,
    string? Band,
    string? Standard,
    string Security,
    bool IsConnected,
    bool HasProfile,
    int AccessPoints);

public sealed record WifiStatus(
    bool HasAdapter,
    string? AdapterName,
    string? State,
    WifiConnection? Connection,
    IReadOnlyList<WifiNetwork> Nearby,
    string? Problem);

public sealed record PingResult(string Target, string Label, long? Ms, string? Error);

public static class Wifi
{
    /// <summary>Centre frequency (kHz, as Windows reports it) → channel and band.</summary>
    public static (int Channel, string Band)? FromFrequencyKHz(uint khz)
    {
        int mhz = (int)(khz / 1000);
        if (mhz == 2484) return (14, "2.4 GHz");
        if (mhz is >= 2412 and < 2484) return ((mhz - 2407) / 5, "2.4 GHz");
        if (mhz is >= 5150 and < 5925) return ((mhz - 5000) / 5, "5 GHz");
        if (mhz is >= 5925 and <= 7125) return ((mhz - 5950) / 5, "6 GHz");
        return null;
    }

    public static string? Standard(int phyType) => phyType switch
    {
        4 => "802.11a",
        5 => "802.11b",
        6 => "802.11g",
        7 => "Wi-Fi 4 (802.11n)",
        8 => "Wi-Fi 5 (802.11ac)",
        9 => "802.11ad",
        10 => "Wi-Fi 6 (802.11ax)",
        11 => "Wi-Fi 7 (802.11be)",
        _ => null,
    };

    public static string Security(bool enabled, int auth) => !enabled && auth == 1 ? "Open" : auth switch
    {
        1 => "Open (WEP)",
        2 => "WEP",
        3 => "WPA-Enterprise",
        4 => "WPA-Personal",
        6 => "WPA2-Enterprise",
        7 => "WPA2-Personal",
        8 or 11 => "WPA3-Enterprise",
        9 => "WPA3-Personal",
        10 => "Enhanced Open (OWE)",
        _ => enabled ? "Secured" : "Open",
    };

    public static bool IsWeak(string security) => security is "Open" or "Open (WEP)" or "WEP" or "WPA-Personal" or "WPA-Enterprise";

    /// <summary>Rough dBm from Windows' 0–100 signal quality (linear between -100 and -50 dBm).</summary>
    public static int QualityToDbm(int quality) => quality / 2 - 100;
}

/// <summary>Turns cumulative byte counters into per-second rates.</summary>
public sealed class ThroughputTracker
{
    private readonly Dictionary<string, (long Rx, long Tx, double Seconds)> _last = [];

    public Dictionary<string, Throughput> Update(IEnumerable<NetAdapter> adapters, double nowSeconds)
    {
        var result = new Dictionary<string, Throughput>();
        var seen = new HashSet<string>();
        foreach (var a in adapters)
        {
            seen.Add(a.Id);
            if (_last.TryGetValue(a.Id, out var prev) && nowSeconds > prev.Seconds
                && a.BytesReceived >= prev.Rx && a.BytesSent >= prev.Tx)   // counters reset when an adapter reconnects
            {
                double dt = nowSeconds - prev.Seconds;
                result[a.Id] = new Throughput((a.BytesReceived - prev.Rx) / dt, (a.BytesSent - prev.Tx) / dt);
            }
            _last[a.Id] = (a.BytesReceived, a.BytesSent, nowSeconds);
        }
        foreach (var gone in _last.Keys.Where(k => !seen.Contains(k)).ToList()) _last.Remove(gone);
        return result;
    }
}
