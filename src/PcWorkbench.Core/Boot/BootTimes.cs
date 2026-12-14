using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

namespace PcWorkbench.Core.Boot;

/// <summary>One Windows start, as Windows measured it (Diagnostics-Performance event 100). Times in milliseconds.</summary>
/// <param name="Start">When the PC started.</param>
/// <param name="TotalMs">Until Windows was ready and settled (desktop shown plus the busy time after it).</param>
/// <param name="DesktopMs">Until the desktop appeared.</param>
/// <param name="AfterUpdate">The start that finished installing updates: always slower, never counted as "slower than usual".</param>
public sealed record BootRecord(DateTime Start, double TotalMs, double DesktopMs, bool AfterUpdate, int StartupApps);

public enum SlowdownKind { App, Driver, Service, Device, Windows }

/// <summary>Something Windows says made a start slower (events 101-110).</summary>
/// <param name="Name">The file Windows names (OneDrive.exe, nvlddmkm.sys, a service name).</param>
/// <param name="DelayMs">How much later the start finished because of it.</param>
public sealed record BootSlowdown(DateTime? BootStart, DateTime Logged, SlowdownKind Kind, string Name, string Friendly, double TotalMs, double DelayMs);

public sealed record BootHistory(IReadOnlyList<BootRecord> Boots, IReadOnlyList<BootSlowdown> Slowdowns)
{
    public static readonly BootHistory Empty = new([], []);
}

/// <summary>A culprit across several starts.</summary>
public sealed record BootCulprit(SlowdownKind Kind, string Name, string Friendly, int Starts, double AverageDelayMs);

/// <summary>Turns Diagnostics-Performance events (as XML) into boot records and slow-downs.</summary>
public static class BootLogParser
{
    public const string Log = "Microsoft-Windows-Diagnostics-Performance/Operational";

    public static object? Parse(string xml)
    {
        XDocument doc;
        try { doc = XDocument.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
        if (doc.Root is not { } root) return null;
        XNamespace ns = root.Name.Namespace;
        var system = root.Element(ns + "System");
        if (!int.TryParse(system?.Element(ns + "EventID")?.Value, out int id)) return null;
        if (Time(system?.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value) is not { } logged) return null;
        var data = (root.Element(ns + "EventData")?.Elements(ns + "Data") ?? [])
            .Where(d => d.Attribute("Name") is not null)
            .GroupBy(d => d.Attribute("Name")!.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        string? Get(string name) => data.TryGetValue(name, out var v) && v.Length > 0 ? v : null;
        double Ms(string name) => double.TryParse(Get(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var bootStart = Time(Get("BootStartTime"));

        if (id == 100)
        {
            double total = Ms("BootTime");
            if (total <= 0) return null;
            double desktop = Ms("MainPathBootTime") is > 0 and var m ? m : total;
            bool afterUpdate = string.Equals(Get("BootIsRebootAfterInstall"), "true", StringComparison.OrdinalIgnoreCase);
            int apps = int.TryParse(Get("BootNumStartupApps"), out int n) ? n : 0;
            return new BootRecord(bootStart ?? logged, total, desktop, afterUpdate, apps);
        }
        if (id is >= 101 and <= 110)
        {
            string? name = Get("Name") ?? Get("FileName");
            if (name is null) return null;
            var kind = id switch
            {
                101 => SlowdownKind.App,
                102 => SlowdownKind.Driver,
                103 => SlowdownKind.Service,
                109 => SlowdownKind.Device,
                _ => SlowdownKind.Windows,
            };
            string friendly = Get("FriendlyName") is { } f && !f.Equals(name, StringComparison.OrdinalIgnoreCase) ? f.Trim() : Tidy(name);
            return new BootSlowdown(bootStart, logged, kind, name.Trim(), friendly, Ms("TotalTime"), Ms("DegradationTime"));
        }
        return null;
    }

    private static string Tidy(string name) =>
        name.Trim().EndsWith(".sys", StringComparison.OrdinalIgnoreCase) ? name.Trim()   // drivers are best known by their file name
        : Timeline.TimelineAnalysis.Friendly(Path.GetFileName(name.Trim()));

    private static DateTime? Time(string? text) =>
        text is not null && DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)
            ? DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
            : null;

    public static BootHistory FromXml(IEnumerable<string> events)
    {
        var boots = new List<BootRecord>();
        var slow = new List<BootSlowdown>();
        foreach (var xml in events)
        {
            switch (Parse(xml))
            {
                case BootRecord b: boots.Add(b); break;
                case BootSlowdown s: slow.Add(s); break;
            }
        }
        return new BootHistory(boots.OrderByDescending(b => b.Start).ToList(), slow);
    }
}

public static class BootReader
{
    /// <summary>
    /// Reads Windows' start-up measurements since <paramref name="since"/>. Needs administrator: throws
    /// <see cref="UnauthorizedAccessException"/> otherwise. Returns empty when the log is missing or switched off.
    /// </summary>
    public static BootHistory Read(DateTime since)
    {
        long ms = (long)Math.Max(1, (DateTime.Now - since).TotalMilliseconds);
        string xpath = $"*[System[(EventID>=100 and EventID<=110) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var xml = new List<string>();
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(BootLogParser.Log, PathType.LogName, xpath) { ReverseDirection = true });
            for (int i = 0; i < 2000; i++)
            {
                using var rec = reader.ReadEvent();
                if (rec is null) break;
                try { xml.Add(rec.ToXml()); }
                catch (EventLogException) { }
            }
        }
        catch (EventLogNotFoundException) { return BootHistory.Empty; }
        catch (EventLogException e) when (e is not EventLogNotFoundException) { return BootHistory.Empty; }
        return BootLogParser.FromXml(xml);
    }
}

/// <summary>What the start-up numbers mean.</summary>
public static class BootAnalysis
{
    /// <summary>A start counts as clearly slower when it took 30% longer than usual and at least 10 s more.</summary>
    public const double SlowerFactor = 1.3;
    public const double SlowerByMs = 10_000;

    /// <summary>Slow-downs Windows logged for this start (same start time, or logged within 15 minutes after it).</summary>
    public static IReadOnlyList<BootSlowdown> CulpritsOf(BootRecord boot, BootHistory h, BootRecord? next = null) =>
        h.Slowdowns
            .Where(s => s.BootStart is { } bs
                ? Math.Abs((bs - boot.Start).TotalSeconds) < 2
                : s.Logged >= boot.Start && s.Logged <= boot.Start.AddMinutes(15) && (next is null || s.Logged < next.Start))
            .OrderByDescending(s => s.DelayMs)
            .ToList();

    /// <summary>The usual start time before <paramref name="boot"/>: the middle of up to 10 earlier normal starts (needs 3).</summary>
    public static double? UsualBefore(BootRecord boot, BootHistory h)
    {
        var earlier = h.Boots.Where(b => b.Start < boot.Start && !b.AfterUpdate).OrderByDescending(b => b.Start).Take(10).Select(b => b.TotalMs).ToList();
        return earlier.Count >= 3 ? Median(earlier) : null;
    }

    public static bool IsClearlySlower(BootRecord boot, double? usual) =>
        !boot.AfterUpdate && usual is { } u && boot.TotalMs >= u * SlowerFactor && boot.TotalMs - u >= SlowerByMs;

    /// <summary>The middle start time of normal starts within the window, or null if there are none.</summary>
    public static double? MedianBetween(BootHistory h, DateTime from, DateTime to)
    {
        var list = h.Boots.Where(b => b.Start >= from && b.Start < to && !b.AfterUpdate).Select(b => b.TotalMs).ToList();
        return list.Count == 0 ? null : Median(list);
    }

    /// <summary>What slowed starts down most over the window, worst first (apps, drivers, services, devices).</summary>
    public static IReadOnlyList<BootCulprit> TopCulprits(BootHistory h, DateTime from, int max = 5)
    {
        var boots = h.Boots.Where(b => b.Start >= from).OrderBy(b => b.Start).ToList();
        var found = new List<BootSlowdown>();
        for (int i = 0; i < boots.Count; i++)
            found.AddRange(CulpritsOf(boots[i], h, i + 1 < boots.Count ? boots[i + 1] : null));
        return found
            .Where(s => s.DelayMs >= 500)
            .GroupBy(s => (s.Kind, Name: s.Name.ToLowerInvariant()))
            .Select(g => new BootCulprit(g.Key.Kind, g.First().Name, g.First().Friendly, g.Select(s => s.BootStart ?? s.Logged).Distinct().Count(), g.Average(s => s.DelayMs)))
            .OrderByDescending(c => c.Starts * c.AverageDelayMs)
            .Take(max)
            .ToList();
    }

    /// <summary>"Started in 38 s (usually 25 s)." plus the worst culprit of that start, for the card and the command bar.</summary>
    public static string Headline(BootHistory h, DateTime now)
    {
        if (h.Boots.Count == 0) return "Windows hasn't recorded any starts yet.";
        var last = h.Boots[0];
        double? usual = UsualBefore(last, h);
        string text = $"Last start took {Duration(last.TotalMs)} (desktop after {Duration(last.DesktopMs)})";
        if (last.AfterUpdate) text += ", while finishing Windows updates";
        else if (usual is { } u && IsClearlySlower(last, u)) text += $", {Duration(last.TotalMs - u)} slower than your usual {Duration(u)}";
        else if (usual is { } u2) text += $", about your usual {Duration(u2)}";
        text += ".";
        if (CulpritsOf(last, h).FirstOrDefault(s => s.DelayMs >= 1000) is { } worst)
            text += $" Slowest: {worst.Friendly}, +{Duration(worst.DelayMs)}.";
        return text;
    }

    /// <summary>"This month 31 s on average, last month 25 s." or null when there isn't enough to compare.</summary>
    public static string? Trend(BootHistory h, DateTime now)
    {
        double? recent = MedianBetween(h, now.AddDays(-30), now.AddMinutes(1));
        double? before = MedianBetween(h, now.AddDays(-60), now.AddDays(-30));
        if (recent is null) return null;
        if (before is null) return $"Usual start in the last 30 days: {Duration(recent.Value)}.";
        string change = Math.Abs(recent.Value - before.Value) < 3000 ? "about the same as"
            : recent > before ? "slower than" : "faster than";
        return $"Usual start in the last 30 days: {Duration(recent.Value)}, {change} the month before ({Duration(before.Value)}).";
    }

    public static string KindLabel(SlowdownKind k) => k switch
    {
        SlowdownKind.App => "Startup app",
        SlowdownKind.Driver => "Driver",
        SlowdownKind.Service => "Service",
        SlowdownKind.Device => "Device",
        _ => "Windows",
    };

    /// <summary>What to do about a culprit, in plain words.</summary>
    public static string Advice(SlowdownKind k) => k switch
    {
        SlowdownKind.App => "If you don't need it the moment you sign in, switch it off at startup. You can still open it yourself.",
        SlowdownKind.Driver => "Updating this driver often helps. See Drivers.",
        SlowdownKind.Service => "Usually belongs to an installed app. If you no longer use that app, uninstall it; otherwise leave it.",
        SlowdownKind.Device => "A device that's slow to get ready (often a drive, dock or USB device). Unplugging unused devices or updating their driver can help.",
        _ => "Windows' own start-up work. It usually settles after a few starts; nothing to do.",
    };

    public static string Duration(double ms)
    {
        var t = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        if (t.TotalSeconds < 10) return $"{t.TotalSeconds:0.#} s";
        if (t.TotalSeconds < 60) return $"{t.TotalSeconds:0} s";
        return t.Seconds == 0 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalMinutes} min {t.Seconds} s";
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        int n = values.Count;
        return n % 2 == 1 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) / 2;
    }
}
