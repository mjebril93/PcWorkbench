using System.Diagnostics.Eventing.Reader;

namespace PcWorkbench.Core.Crashes;

/// <summary>
/// Collects crashes from the event log, Windows Error Reporting's archive and (with administrator rights) the crash
/// dump folder, then merges duplicates: the same crash is usually recorded in two or three places. Read-only.
/// </summary>
public static class CrashReader
{
    public static string WerArchive => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows", "WER", "ReportArchive");

    /// <summary>Everything since <paramref name="since"/>, newest first.</summary>
    public static IReadOnlyList<CrashRecord> ReadAll(DateTime since, bool includeDumps, DumpAnalysisCache? cache = null)
    {
        var all = new List<CrashRecord>();
        all.AddRange(ReadEventLog(since));
        all.AddRange(ReadWerArchive(since));
        if (includeDumps) all.AddRange(ReadDumps(since));
        var merged = FriendlyNames(Merge(all));
        return cache is null ? merged : ApplyAnalyses(merged, cache);
    }

    /// <summary>"steam.exe" → "Steam" from the program's own description, looked up once per program.</summary>
    private static IReadOnlyList<CrashRecord> FriendlyNames(IReadOnlyList<CrashRecord> records)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return records.Select(r =>
        {
            if (r.AppName is not null || r.AppPath is not { } p || !File.Exists(p)) return r;
            if (!names.TryGetValue(p, out var name)) names[p] = name = Privacy.PrivacyRadar.DesktopAppName(p);
            return r with { AppName = name };
        }).ToList();
    }

    /// <summary>Only blue screens from the event log: quick, and readable without administrator rights.</summary>
    public static IReadOnlyList<CrashRecord> ReadBlueScreens(DateTime since) =>
        Merge(Query("System", $"*[System[Provider[@Name='{CrashLogParser.BugCheckProvider}'] and EventID=1001{TimeFilter(since)}]]", since)
            .Concat(Query("System", $"*[System[Provider[@Name='{CrashLogParser.KernelPowerProvider}'] and EventID=41{TimeFilter(since)}]]", since)))
        .Where(r => r.Kind == CrashKind.BlueScreen).ToList();

    public static IEnumerable<CrashRecord> ReadEventLog(DateTime since)
    {
        string t = TimeFilter(since);
        return Query("System", $"*[System[Provider[@Name='{CrashLogParser.BugCheckProvider}'] and EventID=1001{t}]]", since)
            .Concat(Query("System", $"*[System[Provider[@Name='{CrashLogParser.KernelPowerProvider}'] and EventID=41{t}]]", since))
            .Concat(Query("Application", $"*[System[Provider[@Name='{CrashLogParser.AppErrorProvider}'] and EventID=1000{t}]]", since))
            .Concat(Query("Application", $"*[System[Provider[@Name='{CrashLogParser.AppHangProvider}'] and EventID=1002{t}]]", since))
            .Concat(Query("Application", $"*[System[Provider[@Name='{CrashLogParser.WerProvider}'] and EventID=1001{t}]]", since));
    }

    private static string TimeFilter(DateTime since)
    {
        long ms = (long)Math.Max(0, (DateTime.Now - since).TotalMilliseconds);
        return ms <= 0 || since == DateTime.MinValue ? "" : $" and TimeCreated[timediff(@SystemTime) <= {ms}]";
    }

    private static List<CrashRecord> Query(string log, string xpath, DateTime since, int max = 3000)
    {
        var list = new List<CrashRecord>();
        try
        {
            var query = new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            for (int i = 0; i < max; i++)
            {
                using var rec = reader.ReadEvent();
                if (rec is null) break;
                string xml;
                try { xml = rec.ToXml(); }
                catch (EventLogException) { continue; }
                if (CrashLogParser.Parse(xml) is { } c && c.Time >= since) list.Add(c);
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidOperationException) { }
        return list;
    }

    /// <summary>Report.wer files in the archive. Some folders need administrator rights; those are skipped.</summary>
    public static IEnumerable<CrashRecord> ReadWerArchive(DateTime since, string? folder = null)
    {
        folder ??= WerArchive;
        var list = new List<CrashRecord>();
        IEnumerable<DirectoryInfo> dirs;
        try { dirs = new DirectoryInfo(folder).EnumerateDirectories().ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return list; }
        foreach (var dir in dirs)
        {
            try
            {
                if (!WerReport.IsCrashFolder(dir.Name) || dir.LastWriteTime < since) continue;
                string file = Path.Combine(dir.FullName, "Report.wer");
                if (!File.Exists(file)) continue;
                if (WerReport.Parse(File.ReadAllText(file)) is { } c && c.Time >= since) list.Add(c);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return list;
    }

    /// <summary>Blue screens from crash dump files (administrator only). Catches crashes the event log has forgotten.</summary>
    public static IEnumerable<CrashRecord> ReadDumps(DateTime since)
    {
        foreach (var f in CrashDump.ListDumps())
        {
            if (f.LastWriteTime < since) continue;
            if (CrashDump.ReadHeader(f.FullName) is not { } h || h.StopCode == 0) continue;
            yield return new CrashRecord
            {
                Kind = CrashKind.BlueScreen, Time = f.LastWriteTime, StopCode = h.StopCode, Parameters = h.Parameters,
                DumpPath = f.FullName, Source = "crash dump",
            };
        }
    }

    /// <summary>Fills in the culprit from earlier debugger runs.</summary>
    public static IReadOnlyList<CrashRecord> ApplyAnalyses(IReadOnlyList<CrashRecord> records, DumpAnalysisCache cache) =>
        records.Select(r => r is { Kind: CrashKind.BlueScreen, Module: null, DumpPath: { } p } && cache.Get(p)?.Culprit is { } culprit
            ? r with { Module = culprit }
            : r).ToList();

    /// <summary>How close two records of the same blue screen can be (written at crash time vs. at the next boot).</summary>
    public static readonly TimeSpan SameCrashWindow = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The same crash shows up in several places: merge by report id, by dump file, and blue screens close in time.
    /// A sudden restart right next to a blue screen is that blue screen's restart, not a second problem.
    /// </summary>
    public static IReadOnlyList<CrashRecord> Merge(IEnumerable<CrashRecord> records)
    {
        var result = new List<CrashRecord>();
        // Richest records first so they absorb the thinner duplicates.
        foreach (var r in records.OrderByDescending(Richness).ThenByDescending(r => r.Time))
        {
            int i = result.FindIndex(x => SameCrash(x, r));
            if (i >= 0) result[i] = Combine(result[i], r);
            else result.Add(r);
        }
        // Drop sudden restarts that belong to a blue screen.
        result.RemoveAll(r => r.Kind == CrashKind.SuddenRestart
                              && result.Any(b => b.Kind == CrashKind.BlueScreen && (b.Time - r.Time).Duration() <= SameCrashWindow));
        return result.OrderByDescending(r => r.Time).ToList();
    }

    private static bool SameCrash(CrashRecord a, CrashRecord b)
    {
        if (a.Kind != b.Kind) return false;
        if (a.ReportId is not null && b.ReportId is not null && a.ReportId.Equals(b.ReportId, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.DumpPath is not null && b.DumpPath is not null)
            return a.DumpPath.Equals(b.DumpPath, StringComparison.OrdinalIgnoreCase) && (a.Time - b.Time).Duration() <= SameCrashWindow;
        return a.Kind switch
        {
            CrashKind.BlueScreen or CrashKind.SuddenRestart => (a.Time - b.Time).Duration() <= SameCrashWindow
                && (a.StopCode is null || b.StopCode is null || a.StopCode == b.StopCode),
            CrashKind.GraphicsReset => (a.Time - b.Time).Duration() <= TimeSpan.FromMinutes(1),
            // The event and its error report are written within a few seconds of each other.
            _ => string.Equals(a.App, b.App, StringComparison.OrdinalIgnoreCase) && (a.Time - b.Time).Duration() <= TimeSpan.FromMinutes(2),
        };
    }

    private static int Richness(CrashRecord r) =>
        (r.Module is not null ? 4 : 0) + (r.DumpPath is not null ? 2 : 0) + (r.Parameters.Count > 0 ? 1 : 0) + (r.AppName is not null ? 1 : 0);

    private static CrashRecord Combine(CrashRecord keep, CrashRecord other) => keep with
    {
        StopCode = keep.StopCode ?? other.StopCode,
        Parameters = keep.Parameters.Count > 0 ? keep.Parameters : other.Parameters,
        App = keep.App ?? other.App,
        AppName = keep.AppName ?? other.AppName,
        AppPath = keep.AppPath ?? other.AppPath,
        Module = keep.Module ?? other.Module,
        ExceptionCode = keep.ExceptionCode ?? other.ExceptionCode,
        DumpPath = keep.DumpPath ?? other.DumpPath,
        ReportId = keep.ReportId ?? other.ReportId,
        PowerButton = keep.PowerButton || other.PowerButton,
        // The event log time is when Windows came back; keep the earliest, closest to the crash itself.
        Time = keep.Time < other.Time ? keep.Time : other.Time,
    };
}
