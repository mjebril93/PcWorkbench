using System.Globalization;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Connections;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Ask;

/// <summary>
/// Turns PcWorkbench's own records into short fact lines for the model. PcWorkbench works out the answer; the model
/// only puts it into words, so even a small model stays accurate.
/// </summary>
public static class AskFacts
{
    private static string T(DateTime t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);
    private static string Name(string exe) => TimelineAnalysis.Friendly(exe);

    /// <summary>"78 °C (normal)": small models misjudge bare temperatures, so PcWorkbench says what they mean.</summary>
    public static string Temp(float t, bool gpu = false) =>
        $"{t:0} °C ({(t >= (gpu ? 83 : 90) ? "hot" : t >= (gpu ? 75 : 80) ? "warm" : "normal")})";

    public static IEnumerable<string> Slowdown(IReadOnlyList<TimelineSample> samples, AskPeriod period)
    {
        var minutes = samples.Where(s => s.Time >= period.From && s.Time <= period.To).OrderBy(s => s.Time).ToList();
        if (minutes.Count == 0)
        {
            yield return $"PcWorkbench has no Timeline records for {period.Label} (it records while it's running).";
            yield break;
        }
        var moments = TimelineAnalysis.BusyMoments(minutes, 3);
        double avgCpu = minutes.Average(m => m.CpuLoad ?? 0);
        yield return $"Records for {period.Label}: {minutes.Count} minutes, from {T(minutes[0].Time)} to {T(minutes[^1].Time)}. Processor averaged {avgCpu:0}%.";
        double periodMinutes = (period.To - period.From).TotalMinutes;
        if (periodMinutes >= 60 && minutes.Count < periodMinutes * 0.5)
            yield return $"PcWorkbench was only recording for {minutes.Count} of the {periodMinutes:0} minutes (it records while it's running), so it may have missed things.";
        if (moments.Count == 0)
            yield return "Finding: nothing slowed the PC down in the recorded time: no busy or hot stretches (processor stayed under 60% and cool).";
        foreach (var m in moments)
        {
            string who = m.Culprits.Count == 0 ? "no single program stood out"
                : string.Join(", ", m.Culprits.Take(3).Select(c => $"{Name(c.Name)} {c.Cpu:0}%"));
            string temp = m.PeakCpuTemp is { } t ? $", processor peaked at {Temp(t)}" : "";
            yield return $"Busy {T(m.Start)}–{T(m.End)} ({(int)m.Duration.TotalMinutes} min): {m.Reason.ToLowerInvariant()}, processor up to {m.PeakCpuLoad:0}%{temp}. Busiest programs: {who}.";
        }
        if (minutes.Max(m => m.RamPercent) is >= 90 and var ram)
            yield return $"Memory was nearly full (up to {ram:0}%), which also slows a PC down.";
    }

    public static IEnumerable<string> Temperature(IReadOnlyList<TimelineSample> samples, AskPeriod period, float? cpuNow, float? gpuNow, IEnumerable<string> coolingVerdicts)
    {
        if (cpuNow is not null || gpuNow is not null)
            yield return "Right now: " + string.Join(", ", new[] { cpuNow is { } c ? $"processor {Temp(c)}" : null, gpuNow is { } g ? $"graphics card {Temp(g, gpu: true)}" : null }.Where(x => x is not null)) + ".";
        var minutes = samples.Where(s => s.Time >= period.From && s.Time <= period.To).ToList();
        if (minutes.Count > 0)
        {
            var hotCpu = minutes.Where(m => m.CpuTemp is not null).MaxBy(m => m.CpuTemp);
            var hotGpu = minutes.Where(m => m.GpuTemp is not null).MaxBy(m => m.GpuTemp);
            if (hotCpu is not null)
                yield return $"Hottest processor reading {period.Label}: {Temp(hotCpu.CpuTemp!.Value)} at {T(hotCpu.Time)}" + (hotCpu.Top.FirstOrDefault() is { } p ? $" (busiest program then: {Name(p.Name)})" : "") + ".";
            if (hotGpu is not null) yield return $"Hottest graphics card reading {period.Label}: {Temp(hotGpu.GpuTemp!.Value, gpu: true)} at {T(hotGpu.Time)}.";
        }
        yield return "For reference: under 80 °C is comfortable; processors slow themselves down around 90–100 °C, graphics cards around 83–90 °C.";
        foreach (var v in coolingVerdicts) yield return "Cooling check: " + v;
    }

    public static IEnumerable<string> Memory(TimelineSample? latest)
    {
        if (latest is null) { yield return "No recent memory reading."; yield break; }
        yield return $"Memory in use right now: {latest.RamPercent:0}%.";
        var big = latest.Top.OrderByDescending(t => t.MemMb).Take(3).ToList();
        if (big.Count > 0) yield return "Using the most memory: " + string.Join(", ", big.Select(t => $"{Name(t.Name)} {t.MemMb / 1024:0.0} GB")) + ".";
    }

    public static IEnumerable<string> Storage(IEnumerable<(string Name, long Free, long Total)> drives)
    {
        foreach (var (name, free, total) in drives.Where(d => d.Total > 0))
        {
            double pct = free * 100.0 / total;
            yield return $"Drive {name}: {ByteSize.Format(free)} free of {ByteSize.Format(total)} ({pct:0}% free){(pct < 10 ? ", nearly full" : "")}.";
        }
        yield return "The Junk cleaner and Disk usage pages can free up space.";
    }

    public static IEnumerable<string> Crashes(IReadOnlyList<CrashRecord> month, ModuleInfo? graphicsDriver)
    {
        var summary = CrashExplainer.Summarize(month, "in the last 30 days", graphicsDriver);
        yield return summary.Headline;
        foreach (var g in CrashExplainer.Group(month, graphicsDriver).Take(3))
            yield return $"{g.Title} (last {g.Last:ddd d MMM HH:mm}). {g.Meaning} What to do: {g.Advice}";
    }

    public static IEnumerable<string> Power(IReadOnlyList<DayEnergy> days, DateTime now, double? price, string currency, double? wattsNow)
    {
        if (wattsNow is { } w) yield return $"Using about {w:0} W right now (whole PC, estimated).";
        yield return EnergySummary.Headline(days, now, price, currency);
        var week = days.Where(d => d.Day >= now.Date.AddDays(-6)).ToList();
        if (week.Count > 0)
            yield return "Last 7 days: " + string.Join(", ", EnergySummary.Breakdown(week).Select(b => $"{EnergySummary.ActivityName(b.Activity).ToLowerInvariant()} {b.Share * 100:0}%")) + ".";
        if (price is not > 0) yield return "No electricity price is set (Power and cost page), so costs can't be shown.";
    }

    public static IEnumerable<string> Games(IReadOnlyList<GameReport> reports, string? nowPlaying)
    {
        if (nowPlaying is not null) yield return $"{nowPlaying} is running now; its report is made when it closes.";
        if (reports.Count == 0) { yield return "No game sessions recorded yet."; yield break; }
        var last = reports[0];
        yield return $"Last game: {last.Name}, {last.Start:ddd d MMM HH:mm}, {GameReportBuilder.Headline(last)}.";
        foreach (var f in last.Findings.Take(4)) yield return f;
        foreach (var r in reports.Skip(1).Take(2)) yield return $"Before that: {r.Name}, {r.Start:ddd d MMM}, {GameReportBuilder.Headline(r)}.";
    }

    public static IEnumerable<string> Internet(IReadOnlyList<AppActivity> apps, bool counting)
    {
        var online = apps.Where(a => a.Places.Any(p => !p.IsLocal)).ToList();
        if (online.Count == 0) { yield return "No app is talking to the internet right now."; yield break; }
        var ordered = counting ? online.OrderByDescending(a => a.Sent + a.Received).ToList() : online.OrderByDescending(a => a.Connections).ToList();
        yield return $"{online.Count} apps are online right now" + (counting ? " (data counted since the Connections page was opened)." : " (data amounts need administrator, so busiest = most connections).");
        foreach (var a in ordered.Take(4))
        {
            var places = a.Places.Where(p => !p.IsLocal).Take(3).Select(p => (p.Domain ?? p.Display) + (p.Country is { } c ? $" ({c})" : ""));
            string amount = counting ? $"sent {ByteSize.Format(a.Sent)}, received {ByteSize.Format(a.Received)}" : $"{a.Connections} connections";
            string name = Path.GetFileNameWithoutExtension(a.Name);
            yield return $"{name}: {amount}, talking to {string.Join(", ", places)}{(a.HasNew ? "; one of these is a place it never used before" : "")}.";
        }
    }

    /// <summary>A quick health check for "how is my PC doing?".</summary>
    public static IEnumerable<string> Overview(TimelineSample? latest, float? cpuNow, float? gpuNow, CrashSummary crashesWeek,
        IEnumerable<(string Name, long Free, long Total)> drives, IEnumerable<string> coolingProblems)
    {
        if (latest is not null) yield return $"Right now: processor {latest.CpuLoad:0}% busy, memory {latest.RamPercent:0}% used.";
        foreach (var f in Temperature([], new AskPeriod(DateTime.Now, DateTime.Now, "now"), cpuNow, gpuNow, coolingProblems).Where(f => !f.StartsWith("Hottest")))
            yield return f;
        yield return "This week: " + crashesWeek.Headline;
        foreach (var d in drives.Where(d => d.Total > 0 && d.Free * 10 < d.Total))
            yield return $"Drive {d.Name} is nearly full: {ByteSize.Format(d.Free)} free.";
    }
}
