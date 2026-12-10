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
public sealed record HeadlineReadings(float? CpuTemp, float? CpuLoad, float? GpuTemp, float? GpuLoad);

public sealed record HardwareSnapshot(DateTime Timestamp, IReadOnlyList<DeviceReading> Devices, HeadlineReadings Headline)
{
    public static HardwareSnapshot Empty { get; } = new(DateTime.MinValue, [], new HeadlineReadings(null, null, null, null));
}
