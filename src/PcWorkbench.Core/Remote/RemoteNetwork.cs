using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Remote;

/// <summary>The PC's home-network address, and the Windows Firewall rule that lets phones on that network reach the remote.</summary>
public static class RemoteNetwork
{
    public const int DefaultPort = 8765;
    public const string RuleName = "PcWorkbench: phone remote";
    private const int ActionAllow = 1, DirectionIn = 1, ProtocolTcp = 6, ProfileDomain = 1, ProfilePrivate = 2, ProfilePublic = 4;

    /// <summary>
    /// This PC's address on the home network: the IPv4 address of a connected adapter that has a gateway
    /// (Wi-Fi or Ethernet, not VPNs or virtual switches), preferring Ethernet.
    /// </summary>
    public static IPAddress? HomeAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet
                            && !n.Description.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
                            && !n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase)
                            && !n.Description.Contains("VPN", StringComparison.OrdinalIgnoreCase))
                .Select(n => (n, p: n.GetIPProperties()))
                .Where(x => x.p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                .OrderBy(x => x.n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0)
                .SelectMany(x => x.p.UnicastAddresses.Select(u => u.Address))
                .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && HomeNetwork.IsHome(a) && !IPAddress.IsLoopback(a));
        }
        catch (NetworkInformationException)
        {
            return null;
        }
    }

    public static string Url(IPAddress address, int port) => $"http://{address}:{port}/";

    /// <summary>
    /// Allows phones on the local network (only) to reach the remote's port, on private and work networks.
    /// Needs administrator. Throws <see cref="InvalidOperationException"/> with a plain reason when Windows refuses.
    /// </summary>
    public static void AllowThroughFirewall(int port)
    {
        try
        {
            RemoveFirewallRule();
            dynamic rule = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule", throwOnError: true)!)!;
            rule.Name = RuleName;
            rule.Description = "Added by PcWorkbench (Phone remote): lets paired phones on your home network reach it. Removed when you turn the remote off.";
            rule.Protocol = ProtocolTcp;
            rule.LocalPorts = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            rule.RemoteAddresses = "LocalSubnet";
            rule.Direction = DirectionIn;
            rule.Action = ActionAllow;
            rule.Profiles = ProfilePrivate | ProfileDomain;
            rule.Grouping = Connections.FirewallBlocker.Group;
            rule.Enabled = true;
            Policy().Rules.Add(rule);
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Windows Firewall refused the change. Restart PcWorkbench as administrator and try again.", e);
        }
    }

    public static void RemoveFirewallRule()
    {
        try
        {
            dynamic rules = Policy().Rules;
            foreach (dynamic r in rules)
                if ((string?)r.Name == RuleName) { rules.Remove(RuleName); break; }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { }
    }

    /// <summary>True when Windows treats the current network as public, where the rule (private networks only) doesn't apply.</summary>
    public static bool OnPublicNetwork()
    {
        try
        {
            int types = (int)Policy().CurrentProfileTypes;
            return (types & ProfilePublic) != 0 && (types & (ProfilePrivate | ProfileDomain)) == 0;
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException)
        {
            return false;
        }
    }

    private static dynamic Policy() => Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!)!;
}
