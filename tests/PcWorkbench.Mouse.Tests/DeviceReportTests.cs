using PcWorkbench.Mouse.Devices;

namespace PcWorkbench.Mouse.Tests;

public class HidPathTests
{
    [Fact]
    public void Usb_WithInterface()
    {
        var info = HidPath.Parse(@"\\?\HID#VID_0D62&PID_1A2B&MI_01&Col02#8&2b5c&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Assert.Equal(new HidPathInfo(HidTransport.Usb, 0x0D62, 0x1A2B, 1), info);
    }

    [Fact]
    public void Usb_WithoutInterface()
    {
        var info = HidPath.Parse(@"\\?\hid#vid_046d&pid_c077#7&1f8a&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Assert.Equal(new HidPathInfo(HidTransport.Usb, 0x046D, 0xC077, null), info);
    }

    [Fact]
    public void BluetoothClassic_StripsVendorSourcePrefix()
    {
        var info = HidPath.Parse(@"\\?\hid#{00001124-0000-1000-8000-00805f9b34fb}_vid&0002046d_pid&b023&col01#9&aa&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Assert.Equal(new HidPathInfo(HidTransport.Bluetooth, 0x046D, 0xB023, null), info);
    }

    [Fact]
    public void BluetoothLe()
    {
        var info = HidPath.Parse(@"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}&dev&vid_413c&pid_8212&rev_0001&col01#a&bb&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Assert.Equal(new HidPathInfo(HidTransport.BluetoothLe, 0x413C, 0x8212, null), info);
    }

    [Fact]
    public void Unknown_LeavesZeros()
    {
        var info = HidPath.Parse(@"\\?\hid#convertedDevice&col01#5&1#{4d1e55b2-f16f-11cf-88cb-001111000030}");
        Assert.Equal(new HidPathInfo(HidTransport.Other, 0, 0, null), info);
    }
}

public class DeviceReportTests
{
    private static HidDeviceInfo Iface(ushort vid, ushort pid, int mi, ushort page, ushort usage, string product = "") => new()
    {
        Path = $@"\\?\hid#vid_{vid:x4}&pid_{pid:x4}&mi_{mi:x2}#x#{{guid}}",
        VendorId = vid,
        ProductId = pid,
        UsagePage = page,
        Usage = usage,
        Product = product,
    };

    [Fact]
    public void Group_CombinesInterfacesOfOneDevice_SortedByInterface()
    {
        var groups = DeviceReport.Group(
        [
            Iface(0x0D62, 0x1111, 2, 0xFF00, 1),
            Iface(0x046D, 0xC077, 0, 0x01, 2),
            Iface(0x0D62, 0x1111, 0, 0x01, 2, "Gaming Mouse"),
        ]);

        Assert.Equal(2, groups.Count);
        Assert.Equal(0x046D, groups[0].VendorId);
        var mouse = groups[1];
        Assert.Equal([0, 2], mouse.Interfaces.Select(i => i.InterfaceNumber ?? -1));
        Assert.True(mouse.HasVendorInterface);
        Assert.False(groups[0].HasVendorInterface);
    }

    [Fact]
    public void Group_SeparatesTransports()
    {
        var usb = Iface(0x413C, 0x1, 0, 0x01, 2);
        var bt = usb with { Path = @"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}&dev&vid_413c&pid_0001#x" };
        Assert.Equal(2, DeviceReport.Group([usb, bt]).Count);
    }

    [Fact]
    public void Name_PrefersKnownDevice_ThenStrings_ThenVendor()
    {
        Assert.Equal("Alienware AW610M", DeviceReport.Group([Iface(0x0461, 0x4EC0, 0, 1, 2, "x")])[0].Name);
        Assert.Equal("Acme Mouse", DeviceReport.Group([Iface(0x1234, 1, 0, 1, 2, "Mouse") with { Manufacturer = "Acme" }])[0].Name);
        Assert.Equal("Logitech", DeviceReport.Group([Iface(0x046D, 1, 0, 1, 2)])[0].Name);
        Assert.Equal("(no name)", DeviceReport.Group([Iface(0x1234, 1, 0, 1, 2)])[0].Name);
    }

    [Fact]
    public void Format_MarksVendorInterfaces_AndOmitsPaths()
    {
        var text = DeviceReport.Format(
        [
            Iface(0x0D62, 0x1111, 0, 0x01, 2, "Gaming Mouse") with { InputReportLength = 8 },
            Iface(0x0D62, 0x1111, 2, 0xFF02, 1) with { OutputReportLength = 65 },
        ]);

        Assert.Contains("VID 0x0D62  PID 0x1111  USB  Darfon Gaming Mouse", text);
        Assert.Contains("    if 0  page 0x0001 usage 0x0002 Mouse", text);
        Assert.Contains("  * if 2  page 0xFF02 usage 0x0001 Vendor-defined", text);
        Assert.Contains("out 65", text);
        Assert.DoesNotContain(@"\\?\", text);
    }

    [Fact]
    public void Format_DeviceWithoutDetails()
    {
        var text = DeviceReport.Format([Iface(0x1234, 1, 0, 0, 0) with { HasDetails = false }]);
        Assert.Contains("(details unavailable)", text);
    }

    [Theory]
    [InlineData(0x01, 0x02, "Mouse")]
    [InlineData(0x0C, 0x01, "Consumer control")]
    [InlineData(0xFF00, 0x01, "Vendor-defined")]
    [InlineData(0x0D, 0x01, "")]
    public void UsageName(ushort page, ushort usage, string expected) =>
        Assert.Equal(expected, DeviceReport.UsageName(page, usage));
}
