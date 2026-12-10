using System.Globalization;
using System.Text;

namespace PcWorkbench.Mouse.Devices;

/// <summary>One physical device (vendor and product ID on one transport) and its HID interfaces.</summary>
public sealed record DeviceGroup(
    ushort VendorId,
    ushort ProductId,
    HidTransport Transport,
    string Name,
    IReadOnlyList<HidDeviceInfo> Interfaces)
{
    public bool HasVendorInterface => Interfaces.Any(i => i.IsVendorDefined);
}

/// <summary>Groups HID interfaces into devices and formats them as text to copy into DEVICES.md.</summary>
public static class DeviceReport
{
    public static IReadOnlyList<DeviceGroup> Group(IEnumerable<HidDeviceInfo> interfaces) =>
        interfaces
            .GroupBy(i => (i.VendorId, i.ProductId, i.Transport))
            .Select(g => new DeviceGroup(
                g.Key.VendorId,
                g.Key.ProductId,
                g.Key.Transport,
                NameOf(g),
                g.OrderBy(i => i.InterfaceNumber ?? -1).ThenBy(i => i.UsagePage).ThenBy(i => i.Usage).ToList()))
            .OrderBy(d => d.VendorId)
            .ThenBy(d => d.ProductId)
            .ThenBy(d => d.Transport)
            .ToList();

    /// <summary>Plain text without device paths (they hold instance IDs and Bluetooth addresses).</summary>
    public static string Format(IEnumerable<HidDeviceInfo> interfaces)
    {
        var groups = Group(interfaces);
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"{groups.Count} HID devices. * = vendor-defined interface.");
        foreach (var d in groups)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"VID 0x{d.VendorId:X4}  PID 0x{d.ProductId:X4}  {TransportName(d.Transport)}  {d.Name}");
            foreach (var i in d.Interfaces)
                sb.AppendLine(FormatInterface(i));
        }
        return sb.ToString();
    }

    public static string FormatInterface(HidDeviceInfo i)
    {
        var mark = i.IsVendorDefined ? "*" : " ";
        var mi = i.InterfaceNumber is int n ? $"if {n}" : "if -";
        if (!i.HasDetails)
            return $"  {mark} {mi,-5} (details unavailable)";
        return string.Create(CultureInfo.InvariantCulture,
            $"  {mark} {mi,-5} page 0x{i.UsagePage:X4} usage 0x{i.Usage:X4} {UsageName(i.UsagePage, i.Usage),-18} " +
            $"in {i.InputReportLength} out {i.OutputReportLength} feature {i.FeatureReportLength}");
    }

    public static string UsageName(ushort page, ushort usage) => (page, usage) switch
    {
        (0x01, 0x01) => "Pointer",
        (0x01, 0x02) => "Mouse",
        (0x01, 0x05) => "Game pad",
        (0x01, 0x06) => "Keyboard",
        (0x01, 0x08) => "Multi-axis",
        (0x01, 0x80) => "System control",
        (0x0C, 0x01) => "Consumer control",
        (0x06, _) => "Battery/device",
        (>= 0xFF00, _) => "Vendor-defined",
        _ => "",
    };

    public static string TransportName(HidTransport t) => t switch
    {
        HidTransport.Usb => "USB",
        HidTransport.Bluetooth => "Bluetooth",
        HidTransport.BluetoothLe => "Bluetooth LE",
        _ => "Other",
    };

    private static string NameOf(IEnumerable<HidDeviceInfo> interfaces)
    {
        var first = interfaces.First();
        if (KnownDevices.Name(first.VendorId, first.ProductId) is { } known)
            return known;
        var product = interfaces.Select(i => i.Product).FirstOrDefault(p => p.Length > 0);
        var maker = interfaces.Select(i => i.Manufacturer).FirstOrDefault(m => m.Length > 0)
                    ?? KnownDevices.Vendor(first.VendorId);
        return (maker, product) switch
        {
            ({ } m, { } p) => $"{m} {p}",
            (null, { } p) => p,
            ({ } m, null) => m,
            _ => "(no name)",
        };
    }
}
