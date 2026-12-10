namespace PcWorkbench.Mouse.Devices;

/// <summary>Devices we can name by vendor and product ID. Sources are in docs/DEVICES.md.</summary>
public static class KnownDevices
{
    private static readonly Dictionary<(ushort Vid, ushort Pid), string> Names = new()
    {
        // From alienfx-tools issue #73; useful to compare against the AW720M.
        [(0x0461, 0x4EC0)] = "Alienware AW610M",
        // Seen on MJ's PC 10 Dec 2026 (MouseMaster Devices scans).
        [(0x413C, 0x3029)] = "Alienware AW720M (2.4 GHz dongle)",
        [(0x413C, 0x3028)] = "Alienware AW720M (USB cable)",
        [(0x413C, 0x8206)] = "Alienware AW720M (Bluetooth)",
    };

    private static readonly Dictionary<ushort, string> Vendors = new()
    {
        [0x0461] = "Primax",
        [0x045E] = "Microsoft",
        [0x046D] = "Logitech",
        [0x0D62] = "Darfon",
        [0x187C] = "Alienware",
        [0x413C] = "Dell",
    };

    public static string? Name(ushort vendorId, ushort productId) =>
        Names.GetValueOrDefault((vendorId, productId));

    public static string? Vendor(ushort vendorId) => Vendors.GetValueOrDefault(vendorId);
}
