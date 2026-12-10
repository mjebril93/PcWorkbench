using PcWorkbench.Core.Hardware;

namespace PcWorkbench.Core.Tests;

public class HeadlinePickerTests
{
    private static SensorReading T(string name, float v) => new(name, name, SensorKind.Temperature, v, v, v);
    private static SensorReading L(string name, float v) => new(name, name, SensorKind.Load, v, v, v);

    [Fact]
    public void Picks_amd_tctl_and_nvidia_core()
    {
        var devices = new List<DeviceReading>
        {
            new("cpu", "Ryzen", DeviceKind.Cpu, [T("Core (Tctl/Tdie)", 55), T("CCD1 (Tdie)", 50), L("CPU Total", 12)]),
            new("gpu", "GTX 1080", DeviceKind.Gpu, [T("GPU Core", 45), L("GPU Core", 3), L("GPU Memory", 20)]),
        };

        var h = HeadlinePicker.Pick(devices);

        Assert.Equal(55, h.CpuTemp);
        Assert.Equal(12, h.CpuLoad);
        Assert.Equal(45, h.GpuTemp);
        Assert.Equal(3, h.GpuLoad);
    }

    [Fact]
    public void Prefers_gpu_with_core_temp_over_integrated_gpu()
    {
        var devices = new List<DeviceReading>
        {
            new("igpu", "Intel UHD", DeviceKind.Gpu, [L("D3D 3D", 5)]),
            new("dgpu", "RTX", DeviceKind.Gpu, [T("GPU Core", 60), L("GPU Core", 40)]),
        };

        var h = HeadlinePicker.Pick(devices);

        Assert.Equal(60, h.GpuTemp);
        Assert.Equal(40, h.GpuLoad);
    }

    [Fact]
    public void Falls_back_to_hottest_temp_and_null_when_missing()
    {
        var devices = new List<DeviceReading>
        {
            new("cpu", "Intel", DeviceKind.Cpu, [T("Core #1", 50), T("Core #2", 58)]),
        };

        var h = HeadlinePicker.Pick(devices);

        Assert.Equal(58, h.CpuTemp);
        Assert.Null(h.CpuLoad);
        Assert.Null(h.GpuTemp);
    }
}
