using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcWorkbench.Core.Timeline;

/// <summary>A program's average use over one minute.</summary>
public sealed record TopProcess(string Name, double Cpu, double MemMb);

/// <summary>One minute of history. Loads and CPU are averages over the minute, not a single instant; watts are a reading at the minute.</summary>
public sealed record TimelineSample(
    DateTime Time,
    float? CpuTemp,
    float? CpuLoad,
    float? GpuTemp,
    float? GpuLoad,
    float? RamPercent,
    double? NetDownKBs,
    double? NetUpKBs,
    IReadOnlyList<TopProcess> Top,
    float? CpuWatts = null,
    float? GpuWatts = null);

/// <summary>A stretch of minutes where the PC was working hard or running hot, with who was responsible.</summary>
public sealed record BusyMoment(DateTime Start, DateTime End, string Reason, float PeakCpuLoad, float? PeakCpuTemp, float? PeakGpuLoad,
    IReadOnlyList<TopProcess> Culprits)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Stores one JSON line per minute in a file per day (%LOCALAPPDATA%\PcWorkbench\timeline\yyyy-MM-dd.jsonl),
/// keeping the last <see cref="KeepDays"/> days. A damaged line is skipped, never fatal.
/// </summary>
public sealed class TimelineStore
{
    public const int KeepDays = 7;
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private readonly string _folder;
    private readonly Lock _lock = new();

    public TimelineStore(string? folder = null)
    {
        _folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "timeline");
    }

    private string FileFor(DateTime day) => Path.Combine(_folder, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

    public void Append(TimelineSample sample)
    {
        lock (_lock)
        {
            Directory.CreateDirectory(_folder);
            string path = FileFor(sample.Time);
            string line = JsonSerializer.Serialize(sample, Json) + "\n";
            if (!EndsWithNewline(path)) line = "\n" + line; // after a cut-off write, don't glue onto the broken line
            File.AppendAllText(path, line, Encoding.UTF8);
        }
    }

    private static bool EndsWithNewline(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (f.Length == 0) return true;
            f.Seek(-1, SeekOrigin.End);
            return f.ReadByte() == '\n';
        }
        catch (FileNotFoundException)
        {
            return true;
        }
    }

    public IReadOnlyList<TimelineSample> ReadDay(DateTime day)
    {
        string path = FileFor(day.Date);
        var list = new List<TimelineSample>();
        lock (_lock)
        {
            if (!File.Exists(path)) return list;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length == 0) continue;
                    try
                    {
                        if (JsonSerializer.Deserialize<TimelineSample>(line, Json) is { } s) list.Add(s);
                    }
                    catch (JsonException) { } // a half-written line from a crash or power cut
                }
            }
            catch (IOException) { }
        }
        list.Sort((a, b) => a.Time.CompareTo(b.Time));
        return list;
    }

    /// <summary>Days that have any history, newest first.</summary>
    public IReadOnlyList<DateTime> Days()
    {
        if (!Directory.Exists(_folder)) return [];
        return Directory.GetFiles(_folder, "*.jsonl")
            .Select(f => DateTime.TryParseExact(Path.GetFileNameWithoutExtension(f), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateTime?)null)
            .OfType<DateTime>()
            .OrderByDescending(d => d)
            .ToList();
    }

    /// <summary>Deletes days older than <see cref="KeepDays"/>.</summary>
    public int Prune(DateTime today)
    {
        int removed = 0;
        foreach (var d in Days().Where(d => d < today.Date.AddDays(-(KeepDays - 1))))
        {
            try
            {
                File.Delete(FileFor(d));
                removed++;
            }
            catch (IOException) { }
        }
        return removed;
    }

    public void DeleteAll()
    {
        lock (_lock)
        {
            foreach (var d in Days()) try { File.Delete(FileFor(d)); } catch (IOException) { }
        }
    }

    public long SizeBytes() =>
        Directory.Exists(_folder) ? Directory.GetFiles(_folder, "*.jsonl").Sum(f => new FileInfo(f).Length) : 0;
}

public static class TimelineAnalysis
{
    public const float BusyCpu = 60;
    public const float HotCpu = 80;
    public const float BusyGpu = 85;

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng.exe"] = "Microsoft Defender (scanning)",
        ["MpDefenderCoreService.exe"] = "Microsoft Defender",
        ["TiWorker.exe"] = "Windows Update (installing)",
        ["TrustedInstaller.exe"] = "Windows Update (installing)",
        ["wuauclt.exe"] = "Windows Update",
        ["MoUsoCoreWorker.exe"] = "Windows Update",
        ["SearchIndexer.exe"] = "Windows Search (indexing)",
        ["SearchProtocolHost.exe"] = "Windows Search (indexing)",
        ["svchost.exe"] = "Windows services (svchost)",
        ["dwm.exe"] = "Desktop Window Manager",
        ["System"] = "Windows kernel (System)",
        ["Memory Compression"] = "Windows memory compression",
        ["CompatTelRunner.exe"] = "Windows telemetry",
        ["msedge.exe"] = "Microsoft Edge",
        ["chrome.exe"] = "Google Chrome",
        ["firefox.exe"] = "Firefox",
        ["explorer.exe"] = "File Explorer",
        ["audiodg.exe"] = "Windows audio",
        ["WmiPrvSE.exe"] = "WMI (system queries)",
        ["OneDrive.exe"] = "OneDrive",
    };

    /// <summary>A readable name for a program: known Windows parts get their real meaning, others lose ".exe".</summary>
    public static string Friendly(string exe) =>
        Known.TryGetValue(exe, out var name) ? name
        : Privacy.PrivacyRadar.TidyExeName(exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe);

    /// <summary>Picks the top programs from per-process CPU (averaged over the minute) and memory.</summary>
    public static IReadOnlyList<TopProcess> PickTop(IEnumerable<(string Name, double Cpu, double MemMb)> perProgram, int count = 5)
    {
        var all = perProgram.ToList();
        var byCpu = all.Where(p => p.Cpu >= 0.5).OrderByDescending(p => p.Cpu).Take(count);
        var byMem = all.OrderByDescending(p => p.MemMb).Take(2);
        return byCpu.Concat(byMem)
            .DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(p => new TopProcess(p.Name, Math.Round(p.Cpu, 1), Math.Round(p.MemMb)))
            .ToList();
    }

    /// <summary>Who used the most CPU across a set of minutes (averaged over all of them).</summary>
    public static IReadOnlyList<TopProcess> Culprits(IReadOnlyList<TimelineSample> minutes, int count = 4)
    {
        if (minutes.Count == 0) return [];
        return minutes.SelectMany(m => m.Top)
            .GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TopProcess(g.Key, Math.Round(g.Sum(t => t.Cpu) / minutes.Count, 1), Math.Round(g.Max(t => t.MemMb))))
            .Where(t => t.Cpu >= 1)
            .OrderByDescending(t => t.Cpu)
            .Take(count)
            .ToList();
    }

    private static bool IsBusy(TimelineSample s) =>
        s.CpuLoad >= BusyCpu || s.CpuTemp >= HotCpu || s.GpuLoad >= BusyGpu;

    /// <summary>
    /// Runs of busy or hot minutes (short pauses of up to 2 minutes are bridged; single blips are ignored),
    /// worst first.
    /// </summary>
    public static IReadOnlyList<BusyMoment> BusyMoments(IReadOnlyList<TimelineSample> day, int max = 8)
    {
        var runs = new List<List<TimelineSample>>();
        List<TimelineSample>? current = null;
        DateTime lastBusy = DateTime.MinValue;
        foreach (var s in day)
        {
            if (IsBusy(s))
            {
                if (current is null || s.Time - lastBusy > TimeSpan.FromMinutes(3))
                {
                    current = [];
                    runs.Add(current);
                }
                current.Add(s);
                lastBusy = s.Time;
            }
        }

        return runs
            .Where(r => r.Count >= 2)
            .Select(r =>
            {
                float peakCpu = r.Max(s => s.CpuLoad ?? 0);
                float? peakTemp = r.Max(s => s.CpuTemp);
                float? peakGpu = r.Max(s => s.GpuLoad);
                bool cpuBusy = peakCpu >= BusyCpu, gpuBusy = peakGpu >= BusyGpu, hot = peakTemp >= HotCpu;
                var parts = new List<string>();
                if (cpuBusy) parts.Add(hot ? "CPU busy and hot" : "CPU busy");
                if (gpuBusy) parts.Add("graphics card busy");
                if (hot && !cpuBusy) parts.Add(gpuBusy ? "CPU hot" : "CPU running hot");
                string reason = string.Join(", ", parts);
                reason = char.ToUpperInvariant(reason[0]) + reason[1..];
                return new BusyMoment(r[0].Time, r[^1].Time.AddMinutes(1), reason, peakCpu, peakTemp, peakGpu, Culprits(r));
            })
            .OrderByDescending(m => m.PeakCpuLoad * m.Duration.TotalMinutes + (m.PeakCpuTemp ?? 0))
            .Take(max)
            .OrderBy(m => m.Start)
            .ToList();
    }

    /// <summary>The minutes within ±<paramref name="radius"/> of a time.</summary>
    public static IReadOnlyList<TimelineSample> Around(IReadOnlyList<TimelineSample> day, DateTime time, TimeSpan radius) =>
        day.Where(s => s.Time >= time - radius && s.Time <= time + radius).ToList();

    private static readonly Regex TimeRx = new(
        @"\b(?<yest>yesterday\s+)?(?:at\s+|around\s+)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>am|pm)?(?:\s+yesterday)?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Reads a time from text like "what happened at 3pm", "slow at 15:30", "yesterday 9am". A time later than now
    /// (without "yesterday") means the same time yesterday. Returns null when there's no time in the text.
    /// </summary>
    public static DateTime? ParseTime(string text, DateTime now)
    {
        foreach (Match m in TimeRx.Matches(text))
        {
            int h = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
            int min = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
            string ap = m.Groups["ap"].Value.ToLowerInvariant();
            // A bare number is only a time with "at"/"around" or am/pm: "kill 3 processes" isn't.
            bool explicitTime = m.Groups["m"].Success || ap.Length > 0 || m.Value.TrimStart().StartsWith("at", StringComparison.OrdinalIgnoreCase)
                                || m.Value.TrimStart().StartsWith("around", StringComparison.OrdinalIgnoreCase);
            if (!explicitTime || min > 59) continue;
            if (ap == "pm" && h < 12) h += 12;
            else if (ap == "am" && h == 12) h = 0;
            if (h > 23) continue;
            bool yesterday = m.Groups["yest"].Success || text.Contains("yesterday", StringComparison.OrdinalIgnoreCase);
            var t = now.Date.AddHours(h).AddMinutes(min);
            if (yesterday || t > now) t = t.AddDays(-1);
            return t;
        }
        return null;
    }
}
