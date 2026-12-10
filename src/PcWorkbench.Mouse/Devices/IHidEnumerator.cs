namespace PcWorkbench.Mouse.Devices;

/// <summary>Lists connected HID interfaces. Implementations must only read descriptors, never reports.</summary>
public interface IHidEnumerator
{
    IReadOnlyList<HidDeviceInfo> Enumerate();
}
