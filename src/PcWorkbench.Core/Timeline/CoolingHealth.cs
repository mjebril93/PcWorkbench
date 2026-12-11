using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PcWorkbench.Core.Timeline;

/// <summary>
/// How hot one device ran on one day: median temperature while idle and while busy.
/// Kept for a year (one line per day), long after the minute-by-minute Timeline is gone.
/// </summary>
public sealed record DeviceDay(float? IdleTemp, int IdleMinutes, float? BusyTemp, int BusyMinutes, float? BusyLoad);

public sealed record ThermalDay(DateTime Day, DeviceDay Cpu, DeviceDay Gpu);

public enum CoolingStatus { Learning, Normal, Watch, CheckCooling, NoData }

/// <summary>The verdict for one device.</summary>
public sealed record CoolingVerdict(
    string Device,
    CoolingStatus Status,
    string Title,
    string Text,
    float? BaselineRise,
    float? RecentRise,
    float? RecentBusyTemp,
    int DaysWithData);

/// <summary>A month's average "rise under load", for the trend list.</summary>
public sealed record MonthRise(DateTime Month, float? CpuRise, float? GpuRise);

/// <summary>
/// Spots cooling getting worse (dust, dried thermal paste, a failing fan) from the Timeline's minute samples.
///
/// Room temperature moves idle and busy temperatures up together, but clogged cooling mostly hurts under load.
/// So the measure is the <b>rise</b>: busy temperature minus idle temperature on the same day. Comparing the
/// recent rise with the rise when PcWorkbench started learning cancels out the seasons.
/// </summary>
public static class CoolingAnalysis
{
    public const float IdleMaxLoad = 10;   // % load counted as idle
    public const float BusyMinLoad = 30;   // % load counted as busy (minute averages: games rarely keep a CPU above 50 %)
    public const int MinIdleMinutes = 20;  // per day, to trust the day's idle median
    public const int MinBusyMinutes = 10;  // per day, to trust the day's busy median
    public const int BaselineDays = 14;    // days with data needed before judging
    public const int RecentDays = 14;      // window compared against the baseline
    public const int MinRecentDays = 3;    // recent days needed before comparing
    public const int DaysNeeded = BaselineDays + MinRecentDays;
    public const float WatchDelta = 5;     // °C more rise than baseline
    public const float WarnDelta = 8;

    public static ThermalDay Summarize(DateTime day, IReadOnlyList<TimelineSample> minutes) => new(
        day.Date,
        Device(minutes.Select(m => (m.CpuLoad, m.CpuTemp))),
        Device(minutes.Select(m => (m.GpuLoad, m.GpuTemp))));

    private static DeviceDay Device(IEnumerable<(float? Load, float? Temp)> minutes)
    {
        var idle = new List<float>();
        var busy = new List<(float Temp, float Load)>();
        foreach (var (load, temp) in minutes)
        {
            if (load is not { } l || temp is not { } t || t <= 0) continue;
            if (l <= IdleMaxLoad) idle.Add(t);
            else if (l >= BusyMinLoad) busy.Add((t, l));
        }
        return new DeviceDay(
            Median(idle), idle.Count,
            Median(busy.Select(b => b.Temp).ToList()), busy.Count,
            busy.Count > 0 ? busy.Average(b => b.Load) : null);
    }

    private static float? Median(List<float> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    /// <summary>The day's rise under load, or null when the day didn't have enough idle and busy time.</summary>
    public static float? Rise(DeviceDay d) =>
        d.IdleMinutes >= MinIdleMinutes && d.BusyMinutes >= MinBusyMinutes && d.IdleTemp is { } i && d.BusyTemp is { } b
            ? b - i
            : null;

    public static CoolingVerdict Judge(string device, IReadOnlyList<ThermalDay> history, Func<ThermalDay, DeviceDay> pick, float hotBusyTemp)
    {
        var usable = history.OrderBy(d => d.Day)
            .Select(d => (d.Day, Dev: pick(d), Rise: Rise(pick(d))))
            .Where(x => x.Rise is not null)
            .ToList();

        if (history.All(d => pick(d).IdleTemp is null && pick(d).BusyTemp is null))
            return new(device, CoolingStatus.NoData, "No temperature readings",
                $"PcWorkbench hasn't been able to read the {device} temperature yet.", null, null, null, 0);

        if (usable.Count < DaysNeeded)
        {
            int have = usable.Count;
            return new(device, CoolingStatus.Learning, $"Learning ({have} of {DaysNeeded} days)",
                $"Learning how your {device} normally heats up. It counts days with at least {MinIdleMinutes} quiet minutes and {MinBusyMinutes} busy minutes (gaming, rendering, big installs). Keep the Timeline recording.",
                null, null, null, have);
        }

        var baseline = usable.Take(BaselineDays).ToList();
        var recent = usable.Skip(BaselineDays).TakeLast(RecentDays).ToList();
        float baseRise = MedianOf(baseline.Select(x => x.Rise!.Value));
        float recentRise = MedianOf(recent.Select(x => x.Rise!.Value));
        float recentBusy = MedianOf(recent.Select(x => x.Dev.BusyTemp!.Value));
        float delta = recentRise - baseRise;
        string since = baseline[0].Day.ToString("MMMM", CultureInfo.CurrentCulture);

        var (status, title, text) = delta switch
        {
            >= WarnDelta => (CoolingStatus.CheckCooling, $"Running {delta:0} °C hotter under load",
                $"Under load your {device} now heats up {recentRise:0} °C above idle, against {baseRise:0} °C in {since}. That usually means dust in the heatsink or fans, or dried-out thermal paste. Cleaning the dust is the first thing to try."),
            >= WatchDelta => (CoolingStatus.Watch, $"Slightly warmer under load (+{delta:0} °C)",
                $"Under load your {device} heats up {recentRise:0} °C above idle, against {baseRise:0} °C in {since}. Not a problem yet; worth a look if it keeps climbing."),
            _ => (CoolingStatus.Normal, "Cooling is fine",
                $"Under load your {device} heats up {recentRise:0} °C above idle, about the same as in {since} ({baseRise:0} °C)."),
        };
        if (recentBusy >= hotBusyTemp && status == CoolingStatus.Normal)
            (status, title, text) = (CoolingStatus.Watch, $"Runs hot under load ({recentBusy:0} °C)",
                text + $" It does run hot when busy ({recentBusy:0} °C), so good airflow matters.");

        return new(device, status, title, text, baseRise, recentRise, recentBusy, usable.Count);
    }

    private static float MedianOf(IEnumerable<float> values) => Median(values.ToList()) ?? 0;

    public static IReadOnlyList<MonthRise> Months(IReadOnlyList<ThermalDay> history) =>
        history.GroupBy(d => new DateTime(d.Day.Year, d.Day.Month, 1))
            .OrderByDescending(g => g.Key)
            .Select(g => new MonthRise(g.Key,
                Avg(g.Select(d => Rise(d.Cpu))),
                Avg(g.Select(d => Rise(d.Gpu)))))
            .Where(m => m.CpuRise is not null || m.GpuRise is not null)
            .ToList();

    private static float? Avg(IEnumerable<float?> values)
    {
        var v = values.OfType<float>().ToList();
        return v.Count == 0 ? null : v.Average();
    }
}

/// <summary>
/// One JSON line per day in %LOCALAPPDATA%\PcWorkbench\thermal-history.jsonl. Filled from the Timeline before its
/// days are pruned, so a year of cooling history costs only a few KB.
/// </summary>
public sealed class ThermalHistoryStore
{
    public const int KeepDays = 400;
    private readonly string _path;
    private readonly Lock _lock = new();

    public ThermalHistoryStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "thermal-history.jsonl");
    }

    public IReadOnlyList<ThermalDay> Read()
    {
        lock (_lock)
        {
            var days = new Dictionary<DateTime, ThermalDay>();
            if (!File.Exists(_path)) return [];
            foreach (var line in File.ReadLines(_path, Encoding.UTF8))
            {
                if (line.Length == 0) continue;
                try
                {
                    if (JsonSerializer.Deserialize<ThermalDay>(line) is { } d) days[d.Day.Date] = d;
                }
                catch (JsonException) { }
            }
            return days.Values.OrderBy(d => d.Day).ToList();
        }
    }

    /// <summary>
    /// Adds a summary for every finished Timeline day not stored yet (today is left until it's over).
    /// Returns how many days were added.
    /// </summary>
    public int UpdateFrom(TimelineStore timeline, DateTime today)
    {
        lock (_lock)
        {
            var have = Read().Select(d => d.Day.Date).ToHashSet();
            var added = timeline.Days()
                .Where(d => d < today.Date && !have.Contains(d.Date))
                .OrderBy(d => d)
                .Select(d => CoolingAnalysis.Summarize(d, timeline.ReadDay(d)))
                .ToList();
            if (added.Count == 0) return 0;

            var all = Read().Concat(added).Where(d => d.Day >= today.Date.AddDays(-KeepDays)).OrderBy(d => d.Day);
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string tmp = _path + ".tmp";
            File.WriteAllLines(tmp, all.Select(d => JsonSerializer.Serialize(d)), Encoding.UTF8);
            File.Move(tmp, _path, overwrite: true);
            return added.Count;
        }
    }

    public void DeleteAll()
    {
        lock (_lock) { if (File.Exists(_path)) File.Delete(_path); }
    }
}
