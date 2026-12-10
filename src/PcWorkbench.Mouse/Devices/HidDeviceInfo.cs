namespace PcWorkbench.Mouse.Devices;

/// <summary>How a HID interface is connected, as far as its device path tells.</summary>
public enum HidTransport
{
    Other,
    Usb,
    Bluetooth,
    BluetoothLe,
}

/// <summary>
/// Descriptors of one HID interface (top-level collection). Read without sending or receiving any
/// report. <see cref="Path"/> identifies the interface on this PC only and is never shown in copied text.
/// </summary>
public sealed record HidDeviceInfo
{
    public required string Path { get; init; }
    public ushort VendorId { get; init; }
    public ushort ProductId { get; init; }
    public ushort Version { get; init; }
    public ushort UsagePage { get; init; }
    public ushort Usage { get; init; }
    public int InputReportLength { get; init; }
    public int OutputReportLength { get; init; }
    public int FeatureReportLength { get; init; }
    public string Manufacturer { get; init; } = "";
    public string Product { get; init; } = "";

    /// <summary>False when Windows wouldn't let us read the descriptors; only path-derived fields are set.</summary>
    public bool HasDetails { get; init; } = true;

    public HidTransport Transport => HidPath.Parse(Path).Transport;

    /// <summary>USB interface number (MI_xx), or null when the path has none.</summary>
    public int? InterfaceNumber => HidPath.Parse(Path).InterfaceNumber;

    /// <summary>Usage pages 0xFF00-0xFFFF are vendor-defined: where vendor tools usually talk to a mouse.</summary>
    public bool IsVendorDefined => UsagePage >= 0xFF00;
}
