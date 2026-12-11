namespace PcWorkbench.Core.Hardware;

/// <summary>Chooses the one sensor per device that best represents "CPU temp", "GPU load" etc. Names differ per vendor.</summary>
public static class HeadlinePicker
{
    // Order matters: first match wins.
    private static readonly string[] CpuTempNames = ["Core (Tctl/Tdie)", "CPU Package", "Core (Tctl)", "Tdie", "Core Average", "CPU Cores"];
    private static readonly string[] CpuLoadNames = ["CPU Total"];
    private static readonly string[] GpuTempNames = ["GPU Core", "GPU Hot Spot"];
    private static readonly string[] GpuLoadNames = ["GPU Core", "D3D 3D"];
    private static readonly string[] CpuPowerNames = ["Package", "CPU Package"];
    private static readonly string[] GpuPowerNames = ["GPU Package", "GPU Power", "GPU Board Power", "GPU Core"];

    public static HeadlineReadings Pick(IReadOnlyList<DeviceReading> devices)
    {
        var cpu = devices.FirstOrDefault(d => d.Kind == DeviceKind.Cpu);
        // Laptops often have an integrated + a dedicated GPU; prefer the busier/hotter dedicated one by taking the
        // first GPU that actually reports a core temperature, then fall back to any GPU.
        var gpus = devices.Where(d => d.Kind == DeviceKind.Gpu).ToList();
        var gpu = gpus.FirstOrDefault(g => Find(g, SensorKind.Temperature, GpuTempNames) is not null) ?? gpus.FirstOrDefault();

        return new HeadlineReadings(
            CpuTemp: Find(cpu, SensorKind.Temperature, CpuTempNames) ?? MaxOf(cpu, SensorKind.Temperature),
            CpuLoad: Find(cpu, SensorKind.Load, CpuLoadNames),
            GpuTemp: Find(gpu, SensorKind.Temperature, GpuTempNames) ?? MaxOf(gpu, SensorKind.Temperature),
            GpuLoad: Find(gpu, SensorKind.Load, GpuLoadNames),
            CpuPower: Find(cpu, SensorKind.Power, CpuPowerNames),
            GpuPower: Find(gpu, SensorKind.Power, GpuPowerNames));
    }

    private static float? Find(DeviceReading? device, SensorKind kind, string[] names)
    {
        if (device is null) return null;
        foreach (string name in names)
        {
            var match = device.Sensors.FirstOrDefault(s => s.Kind == kind && s.Value is not null
                && s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match.Value;
        }
        return null;
    }

    private static float? MaxOf(DeviceReading? device, SensorKind kind) =>
        device?.Sensors.Where(s => s.Kind == kind && s.Value is > 0).Max(s => s.Value);
}
