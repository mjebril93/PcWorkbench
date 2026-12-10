using PcWorkbench.Core.Network;

namespace PcWorkbench.Core.Tests;

public class NetworkTests
{
    [Theory]
    [InlineData(2412000u, 1, "2.4 GHz")]
    [InlineData(2437000u, 6, "2.4 GHz")]
    [InlineData(2484000u, 14, "2.4 GHz")]
    [InlineData(5180000u, 36, "5 GHz")]
    [InlineData(5745000u, 149, "5 GHz")]
    [InlineData(5955000u, 1, "6 GHz")]
    [InlineData(6115000u, 33, "6 GHz")]
    public void Frequency_maps_to_channel_and_band(uint khz, int channel, string band) =>
        Assert.Equal((channel, band), Wifi.FromFrequencyKHz(khz));

    [Fact]
    public void Unknown_frequency_has_no_channel() => Assert.Null(Wifi.FromFrequencyKHz(900000));

    [Theory]
    [InlineData(false, 1, "Open")]
    [InlineData(true, 7, "WPA2-Personal")]
    [InlineData(true, 9, "WPA3-Personal")]
    [InlineData(true, 2, "WEP")]
    public void Security_names(bool secured, int auth, string expected) => Assert.Equal(expected, Wifi.Security(secured, auth));

    [Theory]
    [InlineData("Open", true)]
    [InlineData("WEP", true)]
    [InlineData("WPA2-Personal", false)]
    [InlineData("WPA3-Personal", false)]
    public void Weak_security_is_flagged(string security, bool weak) => Assert.Equal(weak, Wifi.IsWeak(security));

    [Theory]
    [InlineData("Ethernet-QoS Packet Scheduler-0000", true)]
    [InlineData("Wi-Fi-WFP Native MAC Layer LightWeight Filter-0000", true)]
    [InlineData("Wi-Fi-Native WiFi Filter Driver-0000", true)]
    [InlineData("Ethernet", false)]
    [InlineData("Wi-Fi", false)]
    [InlineData("Ethernet 2", false)]
    [InlineData("vEthernet (Default Switch)", false)]
    public void Filter_layers_are_recognised(string name, bool filter) => Assert.Equal(filter, NetworkService.IsFilterLayer(name));

    private static NetAdapter A(string id, long rx, long tx) =>
        new(id, id, id, "Ethernet", true, 0, null, [], [], [], [], false, false, rx, tx);

    [Fact]
    public void Throughput_is_bytes_per_second_between_samples()
    {
        var t = new ThroughputTracker();
        Assert.Empty(t.Update([A("eth", 1000, 500)], 10));          // first sample: no rate yet
        var r = t.Update([A("eth", 5000, 1500)], 12)["eth"];
        Assert.Equal(2000, r.DownBytesPerSec);
        Assert.Equal(500, r.UpBytesPerSec);
    }

    [Fact]
    public void Counter_reset_gives_no_rate_instead_of_a_negative_one()
    {
        var t = new ThroughputTracker();
        t.Update([A("wifi", 9000, 9000)], 1);
        Assert.Empty(t.Update([A("wifi", 100, 100)], 2));          // adapter reconnected
        Assert.Equal(100, t.Update([A("wifi", 300, 200)], 4)["wifi"].DownBytesPerSec);
    }

    [Fact]
    public void Lists_this_pcs_adapters_without_filter_layers()
    {
        var adapters = new NetworkService().GetAdapters();
        Assert.NotEmpty(adapters);
        Assert.DoesNotContain(adapters, a => NetworkService.IsFilterLayer(a.Name));
        Assert.All(adapters, a => Assert.True(a.SpeedBitsPerSecond >= 0));
    }

    [Fact]
    public void Wifi_status_never_throws() => Assert.NotNull(new WifiService().GetStatus(scan: false));
}
