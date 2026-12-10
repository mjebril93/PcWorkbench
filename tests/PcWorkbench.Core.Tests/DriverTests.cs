using PcWorkbench.Core.Drivers;

namespace PcWorkbench.Core.Tests;

public class DriverServiceTests
{
    [Fact]
    public void Lists_installed_drivers_with_third_party_ones_marked()
    {
        var drivers = new DriverService().GetInstalled();
        Assert.True(drivers.Count > 20);
        Assert.All(drivers, d => Assert.False(string.IsNullOrWhiteSpace(d.Device)));
        Assert.Contains(drivers, d => !d.IsThirdParty);
        Assert.All(drivers.Where(d => d.IsThirdParty), d => Assert.StartsWith("oem", d.InfName!, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(unchecked((int)0x80072EE7), "internet")]
    [InlineData(unchecked((int)0x8024002E), "WSUS")]
    [InlineData(unchecked((int)0x80070422), "turned off")]
    [InlineData(unchecked((int)0x80001234), "0x80001234")]
    public void Explains_windows_update_errors(int hr, string expected) =>
        Assert.Contains(expected, DriverService.Explain(hr));

    [Fact]
    public void Install_without_admin_is_refused_before_touching_anything()
    {
        if (PcWorkbench.Core.SystemInfo.Elevation.IsElevated) return;
        Assert.Throws<UnauthorizedAccessException>(() => new DriverService().Install(["anything"]));
    }
}
