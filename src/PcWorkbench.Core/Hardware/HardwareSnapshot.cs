namespace PcWorkbench.Core.Hardware;

public enum SensorKind { Temperature, Load, Clock, Fan, Power, Voltage, Data, Other }

public enum DeviceKind { Cpu, Gpu, Memory, Storage, Motherboard, Other }

public sealed record SensorReading(string Id, string Name, SensorKind Kind, float? Value, float? Min, float? Max)
{
    public string Unit => Kind switch
    {
        SensorKind.Temperature => "°C",
        SensorKind.Load => "%",
        SensorKind.Clock => "MHz",
        SensorKind.Fan => "RPM",
        SensorKind.Power => "W",
        SensorKind.Voltage => "V",
        SensorKind.Data => "GB",
        _ => "",
    };
}

public sealed record DeviceReading(string Id, string Name, DeviceKind Kind, IReadOnlyList<SensorReading> Sensors);

/// <summary>The headline numbers shown on graphs and the Dashboard tile. Null when the sensor isn't available.</summary>
/// <summary>The headline values; CpuPower/GpuPower are watts (null when the sensors don't report power).</summary>
public sealed record HeadlineReadings(float? CpuTemp, float? CpuLoad, float? GpuTemp, float? GpuLoad, float? CpuPower = null, float? GpuPower = null);

public sealed record HardwareSnapshot(DateTime Timestamp, IReadOnlyList<DeviceReading> Devices, HeadlineReadings Headline)
{
    public static HardwareSnapshot Empty { get; } = new(DateTime.MinValue, [], new HeadlineReadings(null, null, null, null));
}

public static class DriveTemperature
{
    /// <summary>
    /// The drive's main temperature. NVMe drives also report extra sensors (e.g. the controller on Samsung 970s runs
    /// 30-40 °C hotter); the composite value is what the drive itself uses for throttling and health, so prefer it.
    /// </summary>
    public static float? Main(DeviceReading drive)
    {
        var temps = drive.Sensors.Where(s => s.Kind == SensorKind.Temperature && s.Value is > 0).ToList();
        return (temps.FirstOrDefault(s => s.Name.Contains("Composite", StringComparison.OrdinalIgnoreCase))
                ?? temps.FirstOrDefault(s => s.Name.Equals("Temperature", StringComparison.OrdinalIgnoreCase))
                ?? temps.FirstOrDefault())?.Value;
    }
}
