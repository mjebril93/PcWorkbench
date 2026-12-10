using System.Collections.Concurrent;
using System.Text.Json;

namespace PcWorkbench.Core.Sentinel;

/// <summary>
/// Changes PcWorkbench itself makes (a startup switch, an uninstall, its own sign-in task…) are recorded here so
/// Sentinel doesn't report them back to you as if something else did it.
/// </summary>
public static class OwnChanges
{
    private static readonly ConcurrentDictionary<(string, string), DateTime> Recent = new();

    public static void Record(string kind, string key) => Recent[(kind, key.ToUpperInvariant())] = DateTime.UtcNow;

    public static bool WasOurs(string kind, string key, TimeSpan within) =>
        Recent.TryGetValue((kind, key.ToUpperInvariant()), out var t) && DateTime.UtcNow - t < within;

    public static void Forget(TimeSpan olderThan)
    {
        foreach (var (k, t) in Recent)
            if (DateTime.UtcNow - t > olderThan) Recent.TryRemove(k, out _);
    }
}

public static class SentinelDiff
{
    /// <summary>What changed between two lists of the same kind.</summary>
    public static List<SentinelChange> Compare(string kind, IReadOnlyList<WatchedItem> before, IReadOnlyList<WatchedItem> after, DateTime now)
    {
        var changes = new List<SentinelChange>();
        var old = Index(before);
        var cur = Index(after);

        foreach (var (key, item) in cur)
        {
            if (!old.TryGetValue(key, out var was))
            {
                changes.Add(Make(kind, item, ChangeType.Added, item.Detail, null, now));
                continue;
            }
            if (!string.Equals(Norm(was.Detail), Norm(item.Detail), StringComparison.OrdinalIgnoreCase))
                changes.Add(Make(kind, item, ChangeType.Changed, item.Detail, was.Detail, now));
            else if (was.Enabled == false && item.Enabled == true)
                changes.Add(Make(kind, item, ChangeType.TurnedOn, item.Detail, null, now));
        }
        foreach (var (key, item) in old)
            if (!cur.ContainsKey(key))
                changes.Add(Make(kind, item, ChangeType.Removed, item.Detail, null, now));
        return changes;
    }

    private static Dictionary<string, WatchedItem> Index(IReadOnlyList<WatchedItem> items)
    {
        var d = new Dictionary<string, WatchedItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in items) d.TryAdd(i.Key, i);
        return d;
    }

    private static string Norm(string s) => s.Trim().Trim('"');

    private static SentinelChange Make(string kind, WatchedItem item, ChangeType type, string? detail, string? old, DateTime now) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Time = now,
        Kind = kind,
        Key = item.Key,
        Type = type,
        Name = item.Name,
        Detail = string.IsNullOrWhiteSpace(detail) ? null : detail,
        OldDetail = string.IsNullOrWhiteSpace(old) ? null : old,
    };
}

public sealed record SentinelCheck(IReadOnlyList<SentinelChange> NewChanges, int WatchedCount, bool BaselineCreated, string? Note);

/// <summary>
/// Keeps a baseline of everything watched and a log of what changed, in %LOCALAPPDATA%\PcWorkbench\sentinel.
/// </summary>
public sealed class SentinelEngine
{
    public const int MaxLog = 500;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly string _folder;
    private readonly Func<IReadOnlyList<SourceSnapshot>> _collect;
    private readonly Func<bool> _isElevated;
    private readonly Lock _lock = new();
    private List<SentinelChange>? _log;

    public SentinelEngine(Func<IReadOnlyList<SourceSnapshot>> collect, Func<bool> isElevated, string? folder = null)
    {
        _collect = collect;
        _isElevated = isElevated;
        _folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "sentinel");
    }

    private string BaselinePath => Path.Combine(_folder, "baseline.json");
    private string LogPath => Path.Combine(_folder, "changes.json");

    public DateTime? LastCheck { get; private set; }
    public int WatchedCount { get; private set; }
    public DateTime? WatchingSince => LoadBaseline()?.Taken;

    public event EventHandler? LogChanged;

    /// <summary>Takes a fresh snapshot, compares it with the baseline, logs what changed and moves the baseline forward.</summary>
    public SentinelCheck Check()
    {
        var snapshots = _collect();
        var now = DateTime.Now;
        bool elevated = _isElevated();
        lock (_lock)
        {
            var baseline = LoadBaseline();
            string? note = null;
            bool created = false;
            var found = new List<SentinelChange>();

            if (baseline is null)
            {
                baseline = new Baseline { Taken = now, Elevated = elevated };
                created = true;
            }
            else if (baseline.Elevated != elevated)
            {
                // With and without admin rights Windows shows different sets of tasks and machine-wide entries,
                // so comparing across that boundary would report things that never changed.
                note = elevated
                    ? "Baseline refreshed: PcWorkbench now runs as administrator and can see more."
                    : "Baseline refreshed: PcWorkbench now runs without administrator rights.";
                baseline = new Baseline { Taken = now, Elevated = elevated };
                created = true;
            }

            foreach (var snap in snapshots)
            {
                if (snap.Items is null) continue; // couldn't read: keep the old items, report nothing
                if (!created && baseline.Sources.TryGetValue(snap.Kind, out var before))
                {
                    foreach (var c in SentinelDiff.Compare(snap.Kind, before, snap.Items, now))
                        if (!OwnChanges.WasOurs(c.Kind, c.Key, TimeSpan.FromHours(2))) found.Add(c);
                }
                baseline.Sources[snap.Kind] = snap.Items.ToList();
            }
            OwnChanges.Forget(TimeSpan.FromHours(2));

            SaveBaseline(baseline);
            WatchedCount = baseline.Sources.Values.Sum(v => v.Count);
            LastCheck = now;
            if (found.Count > 0)
            {
                var log = LoadLog();
                log.InsertRange(0, found.OrderBy(c => c.Kind).ThenBy(c => c.Name));
                if (log.Count > MaxLog) log.RemoveRange(MaxLog, log.Count - MaxLog);
                SaveLog(log);
            }
            if (found.Count > 0 || created) LogChanged?.Invoke(this, EventArgs.Empty);
            return new SentinelCheck(found, WatchedCount, created, note);
        }
    }

    public IReadOnlyList<SentinelChange> Changes
    {
        get { lock (_lock) return LoadLog().ToList(); }
    }

    public int UnacknowledgedCount
    {
        get { lock (_lock) return LoadLog().Count(c => !c.Acknowledged); }
    }

    public void Acknowledge(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet();
        lock (_lock)
        {
            var log = LoadLog();
            for (int i = 0; i < log.Count; i++)
                if (set.Contains(log[i].Id)) log[i] = log[i] with { Acknowledged = true };
            SaveLog(log);
        }
        LogChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearLog()
    {
        lock (_lock) SaveLog([]);
        LogChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Forget the baseline: the next check starts watching from scratch.</summary>
    public void ResetBaseline()
    {
        lock (_lock)
        {
            try { File.Delete(BaselinePath); } catch (IOException) { }
        }
    }

    private Baseline? LoadBaseline()
    {
        try
        {
            return File.Exists(BaselinePath) ? JsonSerializer.Deserialize<Baseline>(File.ReadAllText(BaselinePath)) : null;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void SaveBaseline(Baseline b) => WriteAtomic(BaselinePath, JsonSerializer.Serialize(b, Json));

    private List<SentinelChange> LoadLog()
    {
        if (_log is not null) return _log;
        try
        {
            _log = File.Exists(LogPath) ? JsonSerializer.Deserialize<List<SentinelChange>>(File.ReadAllText(LogPath)) ?? [] : [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            _log = [];
        }
        return _log;
    }

    private void SaveLog(List<SentinelChange> log)
    {
        _log = log;
        WriteAtomic(LogPath, JsonSerializer.Serialize(log, Json));
    }

    private void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(_folder);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
