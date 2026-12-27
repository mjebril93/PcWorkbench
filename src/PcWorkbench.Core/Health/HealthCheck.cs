using PcWorkbench.Core.AppUpdates;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Boot;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Drives;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Health;

/// <summary>Most important first.</summary>
public enum HealthLevel { Act, Look, NotChecked, Good }

/// <summary>One line of the health check: what was found, what to do about it, and the page (a --page name) that helps.</summary>
public sealed record HealthFinding(string Area, HealthLevel Level, string Text, string? Advice = null, string? Page = null, int Weight = 0);

public sealed record HealthReport(DateTime When, string Headline, IReadOnlyList<HealthFinding> Findings)
{
    public int ActCount => Findings.Count(f => f.Level == HealthLevel.Act);
    public int LookCount => Findings.Count(f => f.Level == HealthLevel.Look);
}

/// <summary>Turns readings into findings in plain words. Only judges; nothing here changes the PC.</summary>
public static class HealthRules
{
    public const long JunkWorthCleaning = 2L << 30, JunkALot = 10L << 30;

    public static HealthFinding NotChecked(string area, string why, string? page = null) => new(area, HealthLevel.NotChecked, $"{area}: {why}", null, page);

    public static HealthReport Report(IEnumerable<HealthFinding> findings, DateTime now)
    {
        var list = findings.OrderBy(f => f.Level).ThenByDescending(f => f.Weight).ToList();
        int act = list.Count(f => f.Level == HealthLevel.Act), look = list.Count(f => f.Level == HealthLevel.Look), missed = list.Count(f => f.Level == HealthLevel.NotChecked);
        string head = (act, look) switch
        {
            (0, 0) => missed == 0 ? "Your PC looks healthy." : "Nothing wrong in what could be checked.",
            (0, 1) => "Your PC is fine. One thing worth a look.",
            (0, _) => $"Your PC is fine. {look} things worth a look.",
            (1, 0) => "One thing needs your attention.",
            (_, 0) => $"{act} things need your attention.",
            _ => $"{act} thing{(act == 1 ? " needs" : "s need")} your attention, and {look} more {(look == 1 ? "is" : "are")} worth a look.",
        };
        return new HealthReport(now, head, list);
    }

    public static IEnumerable<HealthFinding> Drives(IReadOnlyList<DriveHealth> drives)
    {
        const string area = "Drive health", page = "DriveHealth";
        if (drives.Count == 0) { yield return NotChecked(area, "Windows didn't report any drives.", page); yield break; }
        int problems = 0;
        foreach (var d in drives)
        {
            if (d.Health == DriveHealthState.Unhealthy)
                yield return new(area, HealthLevel.Act, $"{d.Model} is failing, according to Windows.", "Copy your important files off it now, then replace it.", page, 100);
            else if (d.Health == DriveHealthState.Warning)
                yield return new(area, HealthLevel.Act, $"Windows has a warning about {d.Model}.", "Back up what's on it, and plan to replace it.", page, 90);
            else if (d.LifeRemainingPercent is <= 10)
                yield return new(area, HealthLevel.Act, $"{d.Model} is almost worn out ({d.LifeRemainingPercent}% life left).", "Back up what's on it, and plan to replace it.", page, 85);
            else if (d.LifeRemainingPercent is <= 30)
                yield return new(area, HealthLevel.Look, $"{d.Model} has {d.LifeRemainingPercent}% of its life left.", "No hurry, but keep a backup.", page, 40);
            else continue;
            problems++;
        }
        if (problems == 0) yield return new(area, HealthLevel.Good, drives.Count == 1 ? "Your drive is healthy." : $"All {drives.Count} drives are healthy.", null, page);
    }

    /// <summary>Under 5% free (or 5 GB) needs action; under 10% is worth a look. Windows' own drive matters most.</summary>
    public static IEnumerable<HealthFinding> Space(IReadOnlyList<(string Name, long Free, long Total)> drives, string systemDrive)
    {
        const string area = "Free space", page = "DiskUsage";
        int problems = 0;
        foreach (var d in drives.Where(d => LowSpace.Level(d.Free, d.Total) != SpaceLevel.Ok))
        {
            problems++;
            bool system = d.Name.Equals(systemDrive, StringComparison.OrdinalIgnoreCase);
            bool critical = LowSpace.Level(d.Free, d.Total) == SpaceLevel.Critical;
            yield return new(area, critical ? HealthLevel.Act : HealthLevel.Look, $"Drive {d.Name} is {(critical ? "almost" : "nearly")} full: {ByteSize.Format(d.Free)} free.",
                system ? "Windows needs room here for updates. See what takes the most space." : "See what takes the most space.", page, (critical ? 80 : 50) + (system ? 5 : 0));
        }
        if (problems == 0 && drives.Count > 0) yield return new(area, HealthLevel.Good, drives.Count == 1 ? "Enough free space." : "Enough free space on every drive.", null, page);
    }

    public static HealthFinding Junk(long bytes) => bytes >= JunkWorthCleaning
        ? new("Junk", HealthLevel.Look, $"{ByteSize.Format(bytes)} of junk can be cleaned.", "Have a look at the list, then clean what you want.", "Cleaner", bytes >= JunkALot ? 35 : 20)
        : new("Junk", HealthLevel.Good, $"Little junk ({ByteSize.Format(bytes)}).", null, "Cleaner");

    public static HealthFinding Crashes(IReadOnlyList<CrashRecord> lastWeek, ModuleInfo? graphicsDriver)
    {
        var s = CrashExplainer.Summarize(lastWeek, "in the last 7 days", graphicsDriver);
        if (s.SystemCrashes > 0) return new("Crashes", HealthLevel.Act, s.Headline, "See the likely cause and what to do.", "Crashes", 88);
        if (s.GraphicsResets > 0) return new("Crashes", HealthLevel.Look, s.Headline, "See the likely cause and what to do.", "Crashes", 55);
        // A few app crashes are normal; one app that keeps failing isn't.
        var worst = lastWeek.Where(r => r.Kind is CrashKind.AppCrash or CrashKind.AppHang).GroupBy(r => r.DisplayApp).MaxBy(g => g.Count());
        if (worst?.Count() >= 3)
            return new("Crashes", HealthLevel.Look, $"{worst.Key} crashed or froze {worst.Count()} times in the last 7 days.", "Updating or reinstalling it often helps.", "Crashes", 45);
        return new("Crashes", HealthLevel.Good, "No blue screens or repeated crashes in the last 7 days.", null, "Crashes");
    }

    /// <summary>What's hot right now, against the user's own limits.</summary>
    public static HealthFinding Heat(HeadlineReadings now, int cpuLimit, int gpuLimit)
    {
        if (now.CpuTemp is null && now.GpuTemp is null) return NotChecked("Temperature", "couldn't be read.", "Monitor");
        var hot = new List<string>();
        if (now.CpuTemp >= cpuLimit) hot.Add($"the processor is {now.CpuTemp:0} °C");
        if (now.GpuTemp >= gpuLimit) hot.Add($"the graphics card is {now.GpuTemp:0} °C");
        if (hot.Count > 0)
            return new("Temperature", HealthLevel.Act, $"Hot right now: {string.Join(" and ", hot)}.", "Normal for a moment under heavy work. If it stays this hot, check the fans and dust.", "Monitor", 70);
        var parts = new[] { now.CpuTemp is { } c ? $"processor {c:0} °C" : null, now.GpuTemp is { } g ? $"graphics card {g:0} °C" : null }.OfType<string>();
        return new("Temperature", HealthLevel.Good, $"Temperatures are fine: {string.Join(", ", parts)}.", null, "Monitor");
    }

    public static IEnumerable<HealthFinding> Cooling(IReadOnlyList<CoolingVerdict> verdicts) => verdicts
        .Where(v => v.Status is CoolingStatus.CheckCooling or CoolingStatus.Watch)
        .Select(v => new HealthFinding("Cooling", v.Status == CoolingStatus.CheckCooling ? HealthLevel.Act : HealthLevel.Look, v.Title.TrimEnd('.') + ".",
            "Often dust. See the details before you clean anything.", "Monitor", v.Status == CoolingStatus.CheckCooling ? 65 : 38));

    public static HealthFinding StartUp(BootHistory h, DateTime now)
    {
        if (h.Boots.Count == 0) return NotChecked("Start-up", "Windows hasn't recorded any starts yet.", "Startup");
        var last = h.Boots[0];
        double? usual = BootAnalysis.UsualBefore(last, h);
        if (BootAnalysis.IsClearlySlower(last, usual))
            return new("Start-up", HealthLevel.Look, $"The last start took {BootAnalysis.Duration(last.TotalMs)}, slower than your usual {BootAnalysis.Duration(usual!.Value)}.",
                "See what slowed it down.", "Startup", 42);
        double normal = BootAnalysis.MedianBetween(h, now.AddDays(-30), now.AddMinutes(1)) ?? last.TotalMs;
        return normal >= 90_000
            ? new("Start-up", HealthLevel.Look, $"Windows usually takes {BootAnalysis.Duration(normal)} to start.", "Switching off startup apps you don't need helps most.", "Startup", 36)
            : new("Start-up", HealthLevel.Good, $"Windows starts in about {BootAnalysis.Duration(normal)}.", null, "Startup");
    }

    /// <summary>Changes the user hasn't marked as seen, already without Windows' own housekeeping.</summary>
    public static HealthFinding Changes(IReadOnlyList<(string Name, Sentinel.Verdict Verdict)> unseen)
    {
        var check = unseen.Where(c => c.Verdict == Sentinel.Verdict.Check).Select(c => c.Name).Distinct().ToList();
        if (check.Count > 0)
            return new("Changes", HealthLevel.Act, $"Sentinel wants you to check: {string.Join(", ", check.Take(3))}{(check.Count > 3 ? $" and {check.Count - 3} more" : "")}.",
                "See what it is and who made it.", "Sentinel", 75);
        int look = unseen.Count(c => c.Verdict == Sentinel.Verdict.WorthALook);
        return look > 0
            ? new("Changes", HealthLevel.Look, look == 1 ? "One change to this PC is worth a look." : $"{look} changes to this PC are worth a look.", "Mark them as seen once you know them.", "Sentinel", 30)
            : new("Changes", HealthLevel.Good, "No suspicious changes to startup apps, services or tasks.", null, "Sentinel");
    }

    public static HealthFinding AppUpdates(IReadOnlyList<AppUpgrade> updates) => updates.Count switch
    {
        0 => new("App updates", HealthLevel.Good, "Your apps are up to date.", null, "AppUpdates"),
        1 => new("App updates", HealthLevel.Look, $"{updates[0].Name} has a newer version.", "Updates often fix security problems.", "AppUpdates", 22),
        var n => new("App updates", HealthLevel.Look, $"{n} apps have newer versions.", "Updates often fix security problems.", "AppUpdates", n >= 10 ? 33 : 25),
    };

    public static HealthFinding DriverUpdates(int count) => count == 0
        ? new("Drivers", HealthLevel.Good, "Windows Update has no newer drivers.", null, "Drivers")
        : new("Drivers", HealthLevel.Look, count == 1 ? "Windows Update has a newer driver." : $"Windows Update has {count} newer drivers.",
            "Only needed if something isn't working well.", "Drivers", 15);

    public static IEnumerable<HealthFinding> Batteries(IReadOnlyList<BatteryInfo> batteries)
    {
        foreach (var b in batteries.Where(b => b.HealthPercent is not null))
            yield return b.HealthPercent < 60
                ? new("Battery", HealthLevel.Look, $"The battery holds {b.HealthPercent:0}% of what it did when new.", "Expect shorter time unplugged. A new battery fixes it.", "Battery", 28)
                : new("Battery", HealthLevel.Good, $"The battery holds {b.HealthPercent:0}% of what it did when new.", null, "Battery");
    }

    public static HealthFinding? Uptime(TimeSpan on) => on.TotalDays >= 14
        ? new("Restart", HealthLevel.Look, $"This PC hasn't restarted for {(int)on.TotalDays} days.", "A restart finishes updates and clears up slowness.", null, 18) : null;
}
