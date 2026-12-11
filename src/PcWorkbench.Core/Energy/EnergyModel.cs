using System.Globalization;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Energy;

public enum Activity { Idle, Working, Gaming }

/// <summary>How to turn sensor readings into "what the wall socket sees".</summary>
public sealed record PowerSetup(bool IsLaptop, double? RestOfPcWatts = null, double MonitorWatts = 0)
{
    /// <summary>Motherboard, memory, drives, fans, USB: typical values when the user hasn't set their own.</summary>
    public double RestWatts => RestOfPcWatts ?? (IsLaptop ? 6 : 35);

    /// <summary>A desktop power supply wastes some power as heat (about 87% efficient at typical load); a laptop charger is counted in the battery reading.</summary>
    public double Efficiency => IsLaptop ? 0.9 : 0.87;
}

/// <summary>One minute of energy use.</summary>
public sealed record MinuteEnergy(DateTime Time, double Watts, Activity Activity, bool Measured, IReadOnlyList<(string Name, double Wh)> Programs)
{
    public double Wh => Watts / 60;
}

/// <summary>Estimates a minute's power use from the Timeline record. Sensors measure CPU and graphics card; the rest is estimated.</summary>
public static class EnergyModel
{
    public const float GamingGpuLoad = 40, WorkingLoad = 15;

    public static Activity Classify(float? cpuLoad, float? gpuLoad) =>
        gpuLoad >= GamingGpuLoad ? Activity.Gaming
        : cpuLoad >= WorkingLoad || gpuLoad >= WorkingLoad ? Activity.Working
        : Activity.Idle;

    /// <summary>Without a power sensor: a typical CPU idles near 8 W (laptop 3 W) and adds up to ~57 W (laptop 25 W) at full load.</summary>
    public static double EstimateCpuWatts(float? load, bool laptop) =>
        laptop ? 3 + (load ?? 5) / 100.0 * 25 : 8 + (load ?? 5) / 100.0 * 57;

    /// <summary>Without a power sensor: a dedicated graphics card idles near 10 W and adds up to ~140 W; unknown → idle.</summary>
    public static double EstimateGpuWatts(float? load, bool laptop) =>
        laptop ? (load ?? 0) / 100.0 * 30 : 10 + (load ?? 0) / 100.0 * 140;

    /// <param name="batteryWatts">A laptop running on battery: the battery's discharge rate, which already covers the whole laptop.</param>
    public static MinuteEnergy Minute(TimelineSample s, PowerSetup setup, double? batteryWatts = null)
    {
        double cpu = s.CpuWatts is > 0 and < 1000 ? s.CpuWatts.Value : EstimateCpuWatts(s.CpuLoad, setup.IsLaptop);
        double gpu = s.GpuWatts is >= 0 and < 2000 ? s.GpuWatts.Value : EstimateGpuWatts(s.GpuLoad, setup.IsLaptop);
        bool measured;
        double watts;
        if (batteryWatts is > 0)
        {
            watts = batteryWatts.Value + setup.MonitorWatts;
            measured = true;
        }
        else
        {
            watts = (cpu + gpu + setup.RestWatts) / setup.Efficiency + setup.MonitorWatts;
            measured = s.CpuWatts is not null;
        }

        // Share the processor's power out by how much CPU each program used this minute.
        double totalLoad = s.CpuLoad is > 0 ? s.CpuLoad.Value : s.Top.Sum(t => t.Cpu);
        var programs = totalLoad <= 0 ? [] : s.Top.Where(t => t.Cpu > 0)
            .Select(t => (t.Name, Wh: cpu * Math.Min(1, t.Cpu / totalLoad) / setup.Efficiency / 60)).ToList();
        return new MinuteEnergy(s.Time, Math.Round(watts, 1), Classify(s.CpuLoad, s.GpuLoad), measured, programs);
    }
}

/// <summary>One day's energy use, built up minute by minute while PcWorkbench runs.</summary>
public sealed class DayEnergy
{
    public required string Date { get; set; }   // yyyy-MM-dd
    public int Minutes { get; set; }
    public int MeasuredMinutes { get; set; }
    public double IdleWh { get; set; }
    public double WorkingWh { get; set; }
    public double GamingWh { get; set; }
    public Dictionary<string, double> Programs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public double TotalWh => IdleWh + WorkingWh + GamingWh;
    public DateTime Day => DateTime.ParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public double WhFor(Activity a) => a switch { Activity.Gaming => GamingWh, Activity.Working => WorkingWh, _ => IdleWh };

    public void Add(MinuteEnergy m)
    {
        Minutes++;
        if (m.Measured) MeasuredMinutes++;
        switch (m.Activity)
        {
            case Activity.Gaming: GamingWh += m.Wh; break;
            case Activity.Working: WorkingWh += m.Wh; break;
            default: IdleWh += m.Wh; break;
        }
        foreach (var (name, wh) in m.Programs) Programs[name] = Programs.GetValueOrDefault(name) + wh;
        // Keep the file small: only the 15 biggest programs per day.
        if (Programs.Count > 30)
            Programs = Programs.OrderByDescending(kv => kv.Value).Take(15).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }
}
