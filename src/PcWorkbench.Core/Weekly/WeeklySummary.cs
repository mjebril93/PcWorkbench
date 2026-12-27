using System.Globalization;
using PcWorkbench.Core.Boot;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Weekly;

public enum WeekSection { Problems, Hardware, PowerAndGames, StartUp }

/// <summary>One line of the summary: what to say, whether it's a problem, and which page explains more (a --page name).</summary>
public sealed record WeekLine(WeekSection Section, string Text, string? Page, bool IsProblem = false);

public sealed record WeekReport(DateTime From, DateTime To, string Headline, IReadOnlyList<WeekLine> Lines)
{
    public int ProblemCount => Lines.Count(l => l.IsProblem);
    public string Range => $"{From:ddd d MMM} – {To.AddDays(-1):ddd d MMM}";
}

/// <summary>Everything the week's summary is built from, gathered by the app. Replaceable in tests.</summary>
public sealed record WeekInputs
{
    public IReadOnlyList<CrashRecord> Crashes { get; init; } = [];
    public ModuleInfo? GraphicsDriver { get; init; }
    /// <summary>Sentinel's ratings for the week's changes (Windows housekeeping already left out): name and verdict.</summary>
    public IReadOnlyList<(string Name, Sentinel.Verdict Verdict)> Changes { get; init; } = [];
    /// <summary>Cooling warnings, already worded ("CPU cooling is getting worse").</summary>
    public IReadOnlyList<string> CoolingProblems { get; init; } = [];
    public IReadOnlyList<TimelineSample> Minutes { get; init; } = [];
    public IReadOnlyList<(string Name, long Free, long Total)> Drives { get; init; } = [];
    public IReadOnlyList<DayEnergy> Energy { get; init; } = [];
    public double? Price { get; init; }
    public string Currency { get; init; } = "$";
    public IReadOnlyList<GameReport> Games { get; init; } = [];
    public BootHistory? Boot { get; init; }
    public DateTime Now { get; init; } = DateTime.Now;
}

/// <summary>Builds "your week" in plain words: problems first, then hardware, power and games, start-up and uptime.</summary>
public static class WeeklySummary
{
    /// <summary>Monday 00:00 of the week containing <paramref name="day"/>.</summary>
    public static DateTime WeekStart(DateTime day) => day.Date.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>The week to show by default: this one, or on Monday and Tuesday (when it has barely started) the week just past.</summary>
    public static DateTime DefaultWeek(DateTime now)
    {
        var monday = WeekStart(now);
        return now < monday.AddDays(2) ? monday.AddDays(-7) : monday;
    }

    /// <summary>Sunday from 19:00 the week is "done"; the notification is due then (or the next time the PC is on).</summary>
    public static DateTime DueAt(DateTime weekStart) => weekStart.AddDays(6).AddHours(19);

    /// <summary>The week whose summary is due at <paramref name="now"/> but hasn't been shown yet, if any.</summary>
    public static DateTime? DueWeek(DateTime now, DateTime? lastShownWeek)
    {
        var thisWeek = WeekStart(now);
        var due = now >= DueAt(thisWeek) ? thisWeek : thisWeek.AddDays(-7);
        // Only ever catch up on the week just past: no pile of old summaries after a holiday.
        return lastShownWeek is { } last && last >= due ? null : due;
    }

    public static WeekReport Build(DateTime from, DateTime to, WeekInputs w)
    {
        var lines = new List<WeekLine>();
        Problems(from, to, w, lines);
        Hardware(from, to, w, lines);
        PowerAndGames(from, to, w, lines);
        StartUp(from, to, w, lines);
        return new WeekReport(from, to, Headline(lines), lines);
    }

    private static string Headline(List<WeekLine> lines)
    {
        int problems = lines.Count(l => l.IsProblem);
        return problems switch
        {
            0 => "A good week: nothing needs your attention.",
            1 => "One thing worth a look: " + Lower(lines.First(l => l.IsProblem).Text),
            _ => $"{problems} things worth a look.",
        };
    }

    private static string Lower(string s) => s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    private static void Problems(DateTime from, DateTime to, WeekInputs w, List<WeekLine> lines)
    {
        var crashes = w.Crashes.Where(c => c.Time >= from && c.Time < to).ToList();
        var sum = CrashExplainer.Summarize(crashes, to > w.Now ? "this week" : "that week", w.GraphicsDriver);
        if (sum.SystemCrashes + sum.GraphicsResets > 0)
            lines.Add(new(WeekSection.Problems, sum.Headline, "Crashes", IsProblem: true));
        else if (sum.AppCrashes + sum.AppHangs > 0)
        {
            var worst = crashes.Where(c => c.Kind is CrashKind.AppCrash or CrashKind.AppHang && c.App is not null)
                .GroupBy(c => c.App!, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault();
            int n = sum.AppCrashes + sum.AppHangs;
            // A few app crashes a week is normal; flag it only when one app keeps failing.
            bool repeat = worst is not null && worst.Count() >= 3;
            lines.Add(new(WeekSection.Problems,
                $"No blue screens. {Plural(n, "app crash or freeze", "app crashes or freezes")}" +
                (worst is null ? "." : $", most often {TimelineAnalysis.Friendly(worst.Key)} ({worst.Count()}×)."),
                "Crashes", IsProblem: repeat));
        }
        else lines.Add(new(WeekSection.Problems, "No crashes or blue screens.", "Crashes"));

        int check = w.Changes.Count(c => c.Verdict == Sentinel.Verdict.Check);
        int look = w.Changes.Count(c => c.Verdict == Sentinel.Verdict.WorthALook);
        if (check > 0)
            lines.Add(new(WeekSection.Problems, $"Sentinel marked {Plural(check, "change", "changes")} \"Check this\": " +
                string.Join(", ", w.Changes.Where(c => c.Verdict == Sentinel.Verdict.Check).Select(c => c.Name).Distinct().Take(3)) + ".", "Sentinel", IsProblem: true));
        if (look > 0)
            lines.Add(new(WeekSection.Problems, $"Sentinel marked {Plural(look, "change", "changes")} \"Worth a look\".", "Sentinel"));
        if (check == 0 && look == 0)
            lines.Add(new(WeekSection.Problems, w.Changes.Count == 0 ? "No changes to startup apps, services or tasks."
                : $"{Plural(w.Changes.Count, "change", "changes")} to startup apps, services or tasks, all normal.", "Sentinel"));

        foreach (var c in w.CoolingProblems) lines.Add(new(WeekSection.Problems, c, "Monitor", IsProblem: true));
    }

    private static void Hardware(DateTime from, DateTime to, WeekInputs w, List<WeekLine> lines)
    {
        var m = w.Minutes.Where(s => s.Time >= from && s.Time < to).ToList();
        if (m.Count > 0)
        {
            var cpuHot = m.Where(s => s.CpuTemp is not null).MaxBy(s => s.CpuTemp);
            var gpuHot = m.Where(s => s.GpuTemp is not null).MaxBy(s => s.GpuTemp);
            var parts = new List<string>();
            if (cpuHot is not null) parts.Add($"processor {cpuHot.CpuTemp:0} °C ({cpuHot.Time:ddd HH:mm})");
            if (gpuHot is not null) parts.Add($"graphics card {gpuHot.GpuTemp:0} °C ({gpuHot.Time:ddd HH:mm})");
            if (parts.Count > 0) lines.Add(new(WeekSection.Hardware, "Hottest: " + string.Join(", ", parts) + ".", "Timeline"));

            var loads = m.Where(s => s.CpuLoad is not null).Select(s => s.CpuLoad!.Value).ToList();
            if (loads.Count > 0)
            {
                int busyMin = loads.Count(l => l >= 80);
                lines.Add(new(WeekSection.Hardware, $"Processor {loads.Average():0}% busy on average" +
                    (busyMin >= 30 ? $", very busy for {Hours(busyMin)} in total." : "."), "Timeline"));
            }
        }
        foreach (var d in w.Drives.Where(d => Health.LowSpace.Level(d.Free, d.Total) != Health.SpaceLevel.Ok))
            lines.Add(new(WeekSection.Hardware, $"Drive {d.Name} is nearly full: {ByteSize.Format(d.Free)} free.", "DiskUsage", IsProblem: true));
    }

    private static void PowerAndGames(DateTime from, DateTime to, WeekInputs w, List<WeekLine> lines)
    {
        var days = w.Energy.Where(d => DateTime.TryParseExact(d.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                                       && day >= from.Date && day < to).ToList();
        double wh = days.Sum(d => d.TotalWh);
        if (wh > 0)
        {
            string? cost = EnergySummary.FormatCost(wh, w.Price, w.Currency);
            lines.Add(new(WeekSection.PowerAndGames, $"Electricity: about {EnergySummary.FormatEnergy(wh)}" +
                (cost is null ? " (set your price on Power and cost to see the cost)." : $", about {cost}."), "Power"));
        }

        var games = w.Games.Where(g => g.Start >= from && g.Start < to).ToList();
        if (games.Count == 0) lines.Add(new(WeekSection.PowerAndGames, "No games played.", "Games"));
        else
        {
            var minutes = games.Sum(g => (g.End - g.Start).TotalMinutes);
            var top = games.GroupBy(g => g.Name).OrderByDescending(g => g.Sum(x => (x.End - x.Start).TotalMinutes)).First();
            var fps = top.Where(g => g.AvgFps is not null).Select(g => g.AvgFps!.Value).ToList();
            lines.Add(new(WeekSection.PowerAndGames, $"{Plural(games.Count, "game session", "game sessions")}, {Hours((int)minutes)} in all. " +
                $"Most played: {top.Key}" + (fps.Count > 0 ? $", {fps.Average():0} FPS on average." : "."), "Games"));
        }
    }

    private static void StartUp(DateTime from, DateTime to, WeekInputs w, List<WeekLine> lines)
    {
        if (w.Boot is { Boots.Count: > 0 } h && BootAnalysis.MedianBetween(h, from, to) is { } ms)
        {
            var before = BootAnalysis.MedianBetween(h, from.AddDays(-28), from);
            bool slower = before is { } b && ms >= b * 1.3 && ms - b >= 10_000;
            lines.Add(new(WeekSection.StartUp, $"Usual start-up: {BootAnalysis.Duration(ms)}" +
                (before is { } b2 ? (slower ? $", slower than the weeks before ({BootAnalysis.Duration(b2)})." : $" (the weeks before: {BootAnalysis.Duration(b2)}).") : "."),
                "Startup", IsProblem: slower));
        }
        // The Timeline records one sample a minute while PcWorkbench runs, so its minutes are a good measure of time switched on.
        int on = w.Minutes.Count(s => s.Time >= from && s.Time < to);
        if (on > 0) lines.Add(new(WeekSection.StartUp, $"Switched on for about {Hours(on)} (while PcWorkbench was running).", "Timeline"));
    }

    /// <summary>"45 min", "3 h", "12 h 30 min".</summary>
    public static string Hours(int minutes) => minutes < 60 ? $"{minutes} min"
        : minutes % 60 == 0 || minutes >= 600 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
}
