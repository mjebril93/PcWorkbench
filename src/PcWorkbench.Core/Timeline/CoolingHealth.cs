using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PcWorkbench.Core.Timeline;

/// <summary>
/// How hot one device ran on one day: median temperature while idle and while busy.
/// Kept for a year (one line per day), long after the minute-by-minute Timeline is gone.
/// </summary>
public sealed record DeviceDay(float? IdleTemp, int IdleMinutes, float? BusyTemp, int BusyMinutes, float? BusyLoad)
{
    /// <summary>Median temperature per range of load, so days are compared at similar work. Null for days saved before this was recorded.</summary>
    public IReadOnlyList<LoadBand>? Bands { get; init; }
}

/// <summary>The minutes a device spent at <paramref name="MinLoad"/> % load or more, up to the next range.</summary>
public sealed record LoadBand(int MinLoad, int Minutes, float Temp);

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
/// Harder work heats more too, so rises are only ever compared within the same range of load: a heavier game isn't dust.
/// </summary>
public static class CoolingAnalysis
{
    public const float IdleMaxLoad = 5;    // % load counted as idle (at 5-10 % a CPU can already run 8 °C warmer)
    /// <summary>Where each range of load starts. Everyday use rarely gets a CPU past 30 %, so the ranges start low.</summary>
    public static readonly IReadOnlyList<int> BandStarts = [15, 25, 40, 60, 80];
    public const int MinIdleMinutes = 20;  // per day, to trust the day's idle median
    public const int MinBusyMinutes = 5;   // per day and range of load, to trust that median
    public const int MinBandDays = 3;      // days a range of load needs on both sides to be compared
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
            else if (l >= BandStarts[0]) busy.Add((t, l));
        }
        return new DeviceDay(
            Median(idle), idle.Count,
            Median(busy.Select(b => b.Temp).ToList()), busy.Count,
            busy.Count > 0 ? busy.Average(b => b.Load) : null)
        {
            Bands = busy.GroupBy(b => BandStarts.Last(s => b.Load >= s)).OrderBy(g => g.Key)
                .Select(g => new LoadBand(g.Key, g.Count(), Median(g.Select(b => b.Temp).ToList())!.Value)).ToList(),
        };
    }

    private static float? Median(List<float> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1 ? values[mid] : (values[mid - 1] + values[mid]) / 2;
    }

    /// <summary>How far above idle the device ran in each range of load with enough minutes. Empty when the day can't be used.</summary>
    public static IReadOnlyDictionary<int, float> Rises(DeviceDay d) =>
        d.IdleMinutes < MinIdleMinutes || d.IdleTemp is not { } idle || d.Bands is null
            ? new Dictionary<int, float>()
            : d.Bands.Where(b => b.Minutes >= MinBusyMinutes).ToDictionary(b => b.MinLoad, b => b.Temp - idle);

    public static CoolingVerdict Judge(string device, IReadOnlyList<ThermalDay> history, Func<ThermalDay, DeviceDay> pick, float hotBusyTemp)
    {
        var usable = history.OrderBy(d => d.Day)
            .Select(d => (d.Day, Dev: pick(d), Rises: Rises(pick(d))))
            .Where(x => x.Rises.Count > 0)
            .ToList();

        if (history.All(d => pick(d).IdleTemp is null && pick(d).BusyTemp is null))
            return new(device, CoolingStatus.NoData, "No temperature readings",
                $"PcWorkbench hasn't been able to read the {device} temperature yet.", null, null, null, 0);

        if (usable.Count < DaysNeeded)
        {
            int have = usable.Count;
            string last = have == 0 ? "" : $" Last day that counted: {usable[^1].Day.ToString("d MMMM", CultureInfo.CurrentCulture)}.";
            return new(device, CoolingStatus.Learning, $"Learning ({have} of {DaysNeeded} days)",
                $"Learning how your {device} normally heats up. A day counts once it's over, if it had at least {MinIdleMinutes} quiet minutes and {MinBusyMinutes} minutes of similar work.{last}",
                null, null, null, have);
        }

        var baseline = usable.Take(BaselineDays).ToList();
        var recent = usable.Skip(BaselineDays).TakeLast(RecentDays).ToList();
        string since = baseline[0].Day.ToString("MMMM", CultureInfo.CurrentCulture);

        // Compare each range of load with itself; ranges seen on more recent days weigh more.
        var shared = BandStarts
            .Select(b => (Band: b,
                Before: baseline.Where(x => x.Rises.ContainsKey(b)).Select(x => x.Rises[b]).ToList(),
                Now: recent.Where(x => x.Rises.ContainsKey(b)).Select(x => x.Rises[b]).ToList()))
            .Where(b => b.Before.Count >= MinBandDays && b.Now.Count >= MinBandDays)
            .ToList();
        if (shared.Count == 0)
            return new(device, CoolingStatus.Learning, "Nothing similar to compare yet",
                $"Lately your {device} has worked much harder or lighter than in {since}, when PcWorkbench learned what's normal. It compares again after {MinRecentDays} days of similar use.",
                null, null, null, usable.Count);

        float weight = shared.Sum(b => b.Now.Count);
        float baseRise = shared.Sum(b => MedianOf(b.Before) * b.Now.Count) / weight;
        float recentRise = shared.Sum(b => MedianOf(b.Now) * b.Now.Count) / weight;
        int hardest = BandStarts.Last(b => recent.Count(x => x.Rises.ContainsKey(b)) >= MinBandDays);
        float recentBusy = MedianOf(recent.Where(x => x.Rises.ContainsKey(hardest)).Select(x => x.Dev.Bands!.First(b => b.MinLoad == hardest).Temp));
        float delta = recentRise - baseRise;

        var (status, title, text) = delta switch
        {
            >= WarnDelta => (CoolingStatus.CheckCooling, $"Running {delta:0} °C hotter under load",
                $"Doing similar work, your {device} now heats up {recentRise:0} °C above idle, against {baseRise:0} °C in {since}. That usually means dust in the heatsink or fans, or dried-out thermal paste. Cleaning the dust is the first thing to try."),
            >= WatchDelta => (CoolingStatus.Watch, $"Slightly warmer under load (+{delta:0} °C)",
                $"Doing similar work, your {device} heats up {recentRise:0} °C above idle, against {baseRise:0} °C in {since}. Not a problem yet; worth a look if it keeps climbing."),
            _ => (CoolingStatus.Normal, "Cooling is fine",
                $"Doing similar work, your {device} heats up {recentRise:0} °C above idle, about the same as in {since} ({baseRise:0} °C)."),
        };
        if (recentBusy >= hotBusyTemp && status == CoolingStatus.Normal)
            (status, title, text) = (CoolingStatus.Watch, $"Runs hot under load ({recentBusy:0} °C)",
                text + $" It does run hot when busy ({recentBusy:0} °C), so good airflow matters.");

        return new(device, status, title, text, baseRise, recentRise, recentBusy, usable.Count);
    }

    private static float MedianOf(IEnumerable<float> values) => Median(values.ToList()) ?? 0;

    /// <summary>Each month's average rise, in the range of load the device is in most often, so months can be compared.</summary>
    public static IReadOnlyList<MonthRise> Months(IReadOnlyList<ThermalDay> history)
    {
        int? cpu = UsualBand(history.Select(d => d.Cpu)), gpu = UsualBand(history.Select(d => d.Gpu));
        return history.GroupBy(d => new DateTime(d.Day.Year, d.Day.Month, 1))
            .OrderByDescending(g => g.Key)
            .Select(g => new MonthRise(g.Key,
                Avg(g.Select(d => In(d.Cpu, cpu))),
                Avg(g.Select(d => In(d.Gpu, gpu)))))
            .Where(m => m.CpuRise is not null || m.GpuRise is not null)
            .ToList();
    }

    private static int? UsualBand(IEnumerable<DeviceDay> days) =>
        days.SelectMany(d => Rises(d).Keys).GroupBy(b => b).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).Select(g => (int?)g.Key).FirstOrDefault();

    private static float? In(DeviceDay d, int? band) => band is { } b && Rises(d).TryGetValue(b, out float rise) ? rise : null;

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
    /// Adds a summary for every finished Timeline day not stored yet (today is left until it's over), and redoes days
    /// saved before load ranges were recorded while the Timeline still has them. Returns how many days were written.
    /// </summary>
    public int UpdateFrom(TimelineStore timeline, DateTime today)
    {
        lock (_lock)
        {
            var stored = Read();
            var have = stored.Where(d => d.Cpu.Bands is not null && d.Gpu.Bands is not null).Select(d => d.Day.Date).ToHashSet();
            var added = timeline.Days()
                .Where(d => d < today.Date && !have.Contains(d.Date))
                .OrderBy(d => d)
                .Select(d => CoolingAnalysis.Summarize(d, timeline.ReadDay(d)))
                .ToList();
            if (added.Count == 0) return 0;

            var redone = added.Select(d => d.Day.Date).ToHashSet();
            var all = stored.Where(d => !redone.Contains(d.Day.Date)).Concat(added).Where(d => d.Day >= today.Date.AddDays(-KeepDays)).OrderBy(d => d.Day);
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
