using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Network;

public interface INetworkService
{
    IReadOnlyList<NetAdapter> GetAdapters();
    bool? IsConnectedToInternet();
    Task<IReadOnlyList<PingResult>> PingAsync(IReadOnlyList<(string Target, string Label)> targets);
    bool FlushDns();
}

public sealed class NetworkService : INetworkService
{
    private static readonly string[] VirtualHints =
        ["Hyper-V", "Virtual", "VMware", "VirtualBox", "Loopback", "TAP-", "Wintun", "WireGuard", "Tunnel", "Wi-Fi Direct", "Kernel Debug", "WAN Miniport", "Pseudo", "ZeroTier", "Tailscale"];

    public IReadOnlyList<NetAdapter> GetAdapters()
    {
        var list = new List<NetAdapter>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            if (IsFilterLayer(nic.Name)) continue;
            IPInterfaceProperties? props = null;
            try { props = nic.GetIPProperties(); } catch (NetworkInformationException) { }
            IPv4InterfaceProperties? v4 = null;
            try { v4 = props?.GetIPv4Properties(); } catch (NetworkInformationException) { }
            long rx = 0, tx = 0;
            try
            {
                var stats = nic.GetIPStatistics();
                rx = stats.BytesReceived;
                tx = stats.BytesSent;
            }
            catch (NetworkInformationException) { }

            var unicast = props?.UnicastAddresses.Select(u => u.Address).ToList() ?? [];
            string mac = string.Join("-", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
            bool isVirtual = VirtualHints.Any(h => nic.Description.Contains(h, StringComparison.OrdinalIgnoreCase) || nic.Name.Contains(h, StringComparison.OrdinalIgnoreCase));

            list.Add(new NetAdapter(
                nic.Id,
                nic.Name,
                nic.Description,
                Kind(nic),
                nic.OperationalStatus == OperationalStatus.Up,
                nic.OperationalStatus == OperationalStatus.Up ? Math.Max(0, nic.Speed) : 0,
                mac.Length == 0 ? null : mac,
                unicast.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToList(),
                unicast.Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal).Select(a => a.ToString()).ToList(),
                props?.GatewayAddresses.Select(g => g.Address).Where(a => !a.Equals(IPAddress.Any))
                    .OrderBy(a => a.AddressFamily != AddressFamily.InterNetwork).Select(a => a.ToString()).ToList() ?? [],
                props?.DnsAddresses.Where(a => !(a.IsIPv6SiteLocal && a.ToString().StartsWith("fec0", StringComparison.OrdinalIgnoreCase)))
                    .Select(a => a.ToString()).Distinct().ToList() ?? [],
                v4?.IsDhcpEnabled ?? false,
                isVirtual || nic.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase),
                rx,
                tx));
        }
        return list
            .OrderBy(a => a.IsVirtual)
            .ThenByDescending(a => a.IsUp && a.Gateways.Count > 0)
            .ThenByDescending(a => a.IsUp)
            .ThenBy(a => a.Name)
            .ToList();
    }

    /// <summary>
    /// Windows also reports each adapter's filter-driver layers ("Ethernet-QoS Packet Scheduler-0000"); they're the
    /// same adapter, so skip them.
    /// </summary>
    public static bool IsFilterLayer(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name, @"-[^-]*(Filter|Scheduler)[^-]*-\d{4}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static string Kind(NetworkInterface nic)
    {
        if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return "Wi-Fi";
        if (nic.Description.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) return "Bluetooth";
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)
            return VirtualHints.Any(h => nic.Description.Contains(h, StringComparison.OrdinalIgnoreCase)) ? "Virtual" : "Ethernet";
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2) return "Mobile broadband";
        if (nic.NetworkInterfaceType == NetworkInterfaceType.Ppp) return "VPN / dial-up";
        return "Other";
    }

    /// <summary>Windows' own connectivity verdict (Network List Manager): no extra traffic is sent.</summary>
    public bool? IsConnectedToInternet()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            if (type is null) return null;
            dynamic nlm = Activator.CreateInstance(type)!;
            try { return (bool)nlm.IsConnectedToInternet; }
            finally { Marshal.ReleaseComObject(nlm); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<PingResult>> PingAsync(IReadOnlyList<(string Target, string Label)> targets)
    {
        var tasks = targets.Select(async t =>
        {
            using var ping = new Ping();
            try
            {
                var times = new List<long>();
                string? error = null;
                for (int i = 0; i < 4; i++)
                {
                    var reply = await ping.SendPingAsync(t.Target, 2000);
                    if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
                    else error = reply.Status == IPStatus.TimedOut ? "No reply" : reply.Status.ToString();
                }
                return times.Count > 0
                    ? new PingResult(t.Target, t.Label, (long)Math.Round(times.Average()), times.Count < 4 ? $"{4 - times.Count} of 4 lost" : null)
                    : new PingResult(t.Target, t.Label, null, error ?? "No reply");
            }
            catch (PingException e)
            {
                return new PingResult(t.Target, t.Label, null, e.InnerException?.Message ?? e.Message);
            }
        });
        return await Task.WhenAll(tasks);
    }

    public bool FlushDns() => DnsFlushResolverCache();

    [DllImport("dnsapi.dll")]
    private static extern bool DnsFlushResolverCache();
}
