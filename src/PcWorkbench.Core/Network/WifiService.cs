using System.Runtime.InteropServices;
using System.Text;

namespace PcWorkbench.Core.Network;

public interface IWifiService
{
    /// <param name="scan">Ask the adapter for a fresh scan first (takes ~4 s).</param>
    WifiStatus GetStatus(bool scan);
}

/// <summary>Wi-Fi details through the Native Wifi API (wlanapi.dll). No admin needed.</summary>
public sealed class WifiService : IWifiService
{
    public WifiStatus GetStatus(bool scan)
    {
        uint err = WlanOpenHandle(2, IntPtr.Zero, out _, out var handle);
        if (err != 0) return new WifiStatus(false, null, null, null, [], err == 1062 ? null : $"Wi-Fi service unavailable (error {err}).");
        try
        {
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out var listPtr) != 0) return new WifiStatus(false, null, null, null, [], null);
            Guid guid;
            string name;
            int state;
            try
            {
                int count = Marshal.ReadInt32(listPtr);
                if (count == 0) return new WifiStatus(false, null, null, null, [], null);
                IntPtr item = listPtr + 8;                       // first WLAN_INTERFACE_INFO
                guid = Marshal.PtrToStructure<Guid>(item);
                name = Marshal.PtrToStringUni(item + 16) ?? "Wi-Fi";
                state = Marshal.ReadInt32(item + 16 + 512);
            }
            finally
            {
                WlanFreeMemory(listPtr);
            }

            if (scan && state != 0)
            {
                if (WlanScan(handle, ref guid, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0) Thread.Sleep(4000);
            }

            var connection = state == 1 ? CurrentConnection(handle, guid, name) : null;
            var (nearby, problem) = Nearby(handle, guid);
            return new WifiStatus(true, name, StateName(state), connection, nearby, state == 0 ? "The Wi-Fi adapter isn't ready (it may be switched off)." : problem);
        }
        finally
        {
            WlanCloseHandle(handle, IntPtr.Zero);
        }
    }

    private static string StateName(int s) => s switch
    {
        0 => "Not ready",
        1 => "Connected",
        2 => "Ad hoc",
        3 => "Disconnecting",
        4 => "Disconnected",
        5 => "Associating",
        6 => "Discovering",
        7 => "Authenticating",
        _ => "Unknown",
    };

    private static WifiConnection? CurrentConnection(IntPtr handle, Guid guid, string name)
    {
        if (WlanQueryInterface(handle, ref guid, 7, IntPtr.Zero, out _, out var p, IntPtr.Zero) != 0) return null;
        try
        {
            string profile = Marshal.PtrToStringUni(p + 8) ?? "";
            string ssid = Ssid(p + 520);
            string bssid = Mac(p + 560);
            int phy = Marshal.ReadInt32(p + 568);
            int quality = Marshal.ReadInt32(p + 576);
            double rx = Marshal.ReadInt32(p + 580) / 1000.0, tx = Marshal.ReadInt32(p + 584) / 1000.0;
            bool secured = Marshal.ReadInt32(p + 588) != 0;
            int auth = Marshal.ReadInt32(p + 596);

            int? channel = QueryInt(handle, guid, 8);
            int? rssi = QueryInt(handle, guid, 0x10000102);
            string? band = null;
            // Exact band from the connected access point's frequency (channel numbers repeat on 6 GHz).
            foreach (var b in BssEntries(handle, guid))
                if (b.Bssid.Equals(bssid, StringComparison.OrdinalIgnoreCase) && Wifi.FromFrequencyKHz(b.FreqKHz) is { } f)
                {
                    band = f.Band;
                    channel ??= f.Channel;
                }
            band ??= channel is { } c ? (c <= 14 ? "2.4 GHz" : "5 GHz") : null;

            return new WifiConnection(name, ssid, bssid, quality, rssi is < 0 ? rssi : null, channel, band, Wifi.Standard(phy),
                rx, tx, Wifi.Security(secured, auth), string.IsNullOrEmpty(profile) ? null : profile);
        }
        finally
        {
            WlanFreeMemory(p);
        }
    }

    private static int? QueryInt(IntPtr handle, Guid guid, uint opcode)
    {
        if (WlanQueryInterface(handle, ref guid, opcode, IntPtr.Zero, out _, out var p, IntPtr.Zero) != 0) return null;
        try { return Marshal.ReadInt32(p); }
        finally { WlanFreeMemory(p); }
    }

    private sealed record Bss(string Ssid, string Bssid, int Rssi, uint FreqKHz, int Phy);

    private static List<Bss> BssEntries(IntPtr handle, Guid guid)
    {
        var result = new List<Bss>();
        if (WlanGetNetworkBssList(handle, ref guid, IntPtr.Zero, 3, false, IntPtr.Zero, out var p) != 0) return result;
        try
        {
            int count = Marshal.ReadInt32(p + 4);
            for (int i = 0; i < count; i++)
            {
                IntPtr e = p + 8 + i * 360;                       // WLAN_BSS_ENTRY
                result.Add(new Bss(Ssid(e), Mac(e + 40), Marshal.ReadInt32(e + 56), (uint)Marshal.ReadInt32(e + 92), Marshal.ReadInt32(e + 52)));
            }
        }
        finally
        {
            WlanFreeMemory(p);
        }
        return result;
    }

    private static (List<WifiNetwork>, string?) Nearby(IntPtr handle, Guid guid)
    {
        uint err = WlanGetAvailableNetworkList(handle, ref guid, 0, IntPtr.Zero, out var p);
        if (err == 5)
            return ([], "Windows blocks Wi-Fi scanning for desktop apps while location access is off. Turn on Settings > Privacy & security > Location > \"Let desktop apps access your location\" to see nearby networks.");
        if (err == 0x80342002)
            return ([], "Wi-Fi is turned off. Turn it on from the network icon on the taskbar to see nearby networks.");
        if (err != 0) return ([], $"Couldn't list nearby networks (error 0x{err:X8}).");

        var bss = BssEntries(handle, guid);
        var nets = new List<WifiNetwork>();
        try
        {
            int count = Marshal.ReadInt32(p);
            for (int i = 0; i < count; i++)
            {
                IntPtr n = p + 8 + i * 628;                       // WLAN_AVAILABLE_NETWORK
                string ssid = Ssid(n + 512);
                int quality = Marshal.ReadInt32(n + 604);
                bool secured = Marshal.ReadInt32(n + 608) != 0;
                int auth = Marshal.ReadInt32(n + 612);
                int flags = Marshal.ReadInt32(n + 620);
                var aps = bss.Where(b => b.Ssid == ssid).OrderByDescending(b => b.Rssi).ToList();
                var best = aps.FirstOrDefault();
                var freq = best is null ? null : Wifi.FromFrequencyKHz(best.FreqKHz);
                nets.Add(new WifiNetwork(
                    ssid.Length == 0 ? "(hidden network)" : ssid,
                    quality,
                    best?.Rssi,
                    freq?.Channel,
                    freq?.Band,
                    Wifi.Standard(best?.Phy ?? Marshal.ReadInt32(n + 568)),
                    Wifi.Security(secured, auth),
                    (flags & 1) != 0,
                    (flags & 2) != 0,
                    Math.Max(aps.Count, Marshal.ReadInt32(n + 552))));
            }
        }
        finally
        {
            WlanFreeMemory(p);
        }

        // Windows lists a network once per profile; keep the strongest entry per SSID.
        var merged = nets
            .GroupBy(n => n.Ssid)
            .Select(g => g.OrderByDescending(n => n.IsConnected).ThenByDescending(n => n.SignalPercent).First() with
            {
                HasProfile = g.Any(n => n.HasProfile),
            })
            .OrderByDescending(n => n.IsConnected)
            .ThenByDescending(n => n.SignalPercent)
            .ToList();
        return (merged, null);
    }

    private static string Ssid(IntPtr dot11Ssid)
    {
        int len = Math.Clamp(Marshal.ReadInt32(dot11Ssid), 0, 32);
        var bytes = new byte[len];
        Marshal.Copy(dot11Ssid + 4, bytes, 0, len);
        return Encoding.UTF8.GetString(bytes).TrimEnd('\0');
    }

    private static string Mac(IntPtr p)
    {
        var b = new byte[6];
        Marshal.Copy(p, b, 0, 6);
        return string.Join(":", b.Select(x => x.ToString("X2")));
    }

    [DllImport("wlanapi.dll")] private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern uint WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanScan(IntPtr handle, ref Guid iface, IntPtr ssid, IntPtr ie, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern uint WlanQueryInterface(IntPtr handle, ref Guid iface, uint opcode, IntPtr reserved, out uint size, out IntPtr data, IntPtr valueType);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetAvailableNetworkList(IntPtr handle, ref Guid iface, uint flags, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern uint WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}
