using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.Core.Alerts;

public enum TempSource { Cpu, Gpu, Drive }

public sealed record TempReading(TempSource Source, string Name, float? TempC);

public sealed record TempAlert(TempSource Source, string Name, float TempC, int LimitC, DateTime At, bool IsReminder);

/// <summary>
/// Decides when a temperature deserves a notification:
/// it must stay at/over its limit for <see cref="AppSettings.SustainSeconds"/>; after alerting it stays quiet until
/// it cools <see cref="HysteresisC"/> below the limit, or <see cref="AppSettings.RepeatMinutes"/> pass while still hot.
/// </summary>
public sealed class TempAlertEvaluator
{
    public const int HysteresisC = 5;

    private sealed class State
    {
        public DateTime? AboveSince;
        public bool Alerted;
        public DateTime LastAlert;
    }

    private readonly Dictionary<(TempSource, string), State> _states = [];

    public IReadOnlyList<TempAlert> Evaluate(DateTime now, IEnumerable<TempReading> readings, AppSettings settings)
    {
        var alerts = new List<TempAlert>();
        foreach (var r in readings)
        {
            var key = (r.Source, r.Name);
            if (!_states.TryGetValue(key, out var s)) _states[key] = s = new State();
            int limit = Limit(r.Source, settings);

            if (r.TempC is not float t)
            {
                s.AboveSince = null;
                continue;
            }

            if (t >= limit)
            {
                s.AboveSince ??= now;
                bool sustained = now - s.AboveSince.Value >= TimeSpan.FromSeconds(settings.SustainSeconds);
                bool reminderDue = s.Alerted && now - s.LastAlert >= TimeSpan.FromMinutes(Math.Max(1, settings.RepeatMinutes));
                if (sustained && (!s.Alerted || reminderDue))
                {
                    alerts.Add(new TempAlert(r.Source, r.Name, t, limit, now, IsReminder: s.Alerted));
                    s.Alerted = true;
                    s.LastAlert = now;
                }
            }
            else
            {
                s.AboveSince = null;
                if (t <= limit - HysteresisC) s.Alerted = false; // cooled down properly: arm again
            }
        }
        return alerts;
    }

    public static int Limit(TempSource source, AppSettings s) => source switch
    {
        TempSource.Cpu => s.CpuLimitC,
        TempSource.Gpu => s.GpuLimitC,
        _ => s.DriveLimitC,
    };

    /// <summary>CPU and GPU headline temperatures plus the hottest sensor of each drive.</summary>
    public static IReadOnlyList<TempReading> ReadingsFrom(HardwareSnapshot snapshot)
    {
        var cpu = snapshot.Devices.FirstOrDefault(d => d.Kind == DeviceKind.Cpu);
        var gpu = snapshot.Devices.FirstOrDefault(d => d.Kind == DeviceKind.Gpu
                      && d.Sensors.Any(s => s.Kind == SensorKind.Temperature && s.Value is not null))
                  ?? snapshot.Devices.FirstOrDefault(d => d.Kind == DeviceKind.Gpu);
        var list = new List<TempReading>
        {
            new(TempSource.Cpu, cpu?.Name ?? "CPU", snapshot.Headline.CpuTemp),
            new(TempSource.Gpu, gpu?.Name ?? "GPU", snapshot.Headline.GpuTemp),
        };
        foreach (var drive in snapshot.Devices.Where(d => d.Kind == DeviceKind.Storage))
        {
            float? hottest = drive.Sensors.Where(s => s.Kind == SensorKind.Temperature && s.Value is > 0).Max(s => s.Value);
            list.Add(new TempReading(TempSource.Drive, drive.Name, hottest));
        }
        return list;
    }
}
