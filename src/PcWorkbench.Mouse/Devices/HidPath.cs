using System.Globalization;
using System.Text.RegularExpressions;

namespace PcWorkbench.Mouse.Devices;

/// <summary>What can be read from a HID device interface path without opening the device.</summary>
public sealed record HidPathInfo(HidTransport Transport, ushort VendorId, ushort ProductId, int? InterfaceNumber);

public static partial class HidPath
{
    // Service class GUIDs that appear in Bluetooth HID paths.
    private const string BluetoothClassicHid = "{00001124-0000-1000-8000-00805f9b34fb}";
    private const string BluetoothLeHid = "{00001812-0000-1000-8000-00805f9b34fb}";

    /// <summary>
    /// Parses paths such as <c>\\?\hid#vid_0d62&amp;pid_1234&amp;mi_01#...</c> (USB),
    /// <c>\\?\hid#{00001124-...}_vid&amp;0002046d_pid&amp;b023#...</c> (Bluetooth) or
    /// <c>\\?\hid#{00001812-...}&amp;dev&amp;vid_046d&amp;pid_b023#...</c> (Bluetooth LE).
    /// Unknown parts are left as zero or null.
    /// </summary>
    public static HidPathInfo Parse(string path)
    {
        var lower = path.ToLowerInvariant();

        var transport =
            lower.Contains(BluetoothClassicHid) ? HidTransport.Bluetooth :
            lower.Contains(BluetoothLeHid) ? HidTransport.BluetoothLe :
            UsbPattern().IsMatch(lower) ? HidTransport.Usb :
            HidTransport.Other;

        // Bluetooth classic writes the vendor ID as 8 hex digits with a source prefix (0002 = USB-IF).
        var vid = VidPattern().Match(lower) is { Success: true } v ? Hex(v.Groups[1].Value[^4..]) : (ushort)0;
        var pid = PidPattern().Match(lower) is { Success: true } p ? Hex(p.Groups[1].Value) : (ushort)0;
        int? mi = MiPattern().Match(lower) is { Success: true } m ? Hex(m.Groups[1].Value) : null;

        return new HidPathInfo(transport, vid, pid, mi);
    }

    private static ushort Hex(string s) => ushort.Parse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"hid#vid_[0-9a-f]{4}")]
    private static partial Regex UsbPattern();

    [GeneratedRegex(@"vid[_&]([0-9a-f]{8}|[0-9a-f]{4})")]
    private static partial Regex VidPattern();

    [GeneratedRegex(@"pid[_&]([0-9a-f]{4})")]
    private static partial Regex PidPattern();

    [GeneratedRegex(@"[&#]mi_([0-9a-f]{2})")]
    private static partial Regex MiPattern();
}
