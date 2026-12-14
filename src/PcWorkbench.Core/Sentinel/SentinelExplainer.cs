using System.Diagnostics;
using System.Text.RegularExpressions;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.Sentinel;

/// <summary>How much a change deserves attention.</summary>
public enum Verdict
{
    /// <summary>Windows looking after itself: folded away, never notified.</summary>
    Routine,
    /// <summary>An ordinary change from a known program.</summary>
    Normal,
    /// <summary>Probably fine, but unusual enough to check (user folder, no publisher, missing program).</summary>
    WorthALook,
    /// <summary>Touches security: hosts file, Defender exclusions, services running from odd places.</summary>
    Check,
}

/// <summary>A change in plain words: a readable name, where it comes from, and what to make of it.</summary>
public sealed record Explanation(string Name, string? Source, Verdict Verdict, string VerdictText, string? Program);

/// <summary>One row on the Sentinel page: usually one change, or a task Windows removed and re-added with a new ID.</summary>
public sealed record SentinelEntry(SentinelChange Change, IReadOnlyList<SentinelChange> All, bool Renewed)
{
    public IEnumerable<string> Ids => All.Select(c => c.Id);
    public bool Acknowledged => All.All(c => c.Acknowledged);
}

/// <summary>Facts about the PC the explainer needs. Replaceable in tests.</summary>
public sealed record ExplainContext(string WindowsDir, IReadOnlyList<string> ProgramFiles, string UserProfile,
    Func<string, bool> FileExists, Func<string, string?> Publisher)
{
    public static ExplainContext Current { get; } = new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) }
            .Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        File.Exists,
        ReadPublisher);

    private static readonly Dictionary<string, string?> PublisherCache = new(StringComparer.OrdinalIgnoreCase);

    private static string? ReadPublisher(string path)
    {
        lock (PublisherCache)
        {
            if (PublisherCache.TryGetValue(path, out var known)) return known;
            string? company = null;
            try { company = FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim(); }
            catch (Exception e) when (e is FileNotFoundException or IOException or UnauthorizedAccessException) { }
            return PublisherCache[path] = string.IsNullOrEmpty(company) ? null : company;
        }
    }
}

public static partial class SentinelExplainer
{
    /// <summary>Tasks Windows creates and replaces by itself (notifications, tips), by name without their random ID.</summary>
    private static readonly (string Prefix, string Name)[] KnownWindowsTasks =
    [
        ("ActionCenterDeferralTask", "Windows notifications: held-back notification"),
        ("ActionCenterRefreshForExpirationTask", "Windows notifications: clears old notifications"),
        ("ActionCenterTriggerTask", "Windows notifications: scheduled notification"),
        ("SoftLandingCreativeManagementTask", "Windows tips and suggestions"),
        ("SoftLandingTask", "Windows tips and suggestions"),
        ("CreateExplorerShellUnelevatedTask", "Windows: opens File Explorer without admin rights"),
        ("UninstallDeviceTask", "Windows: device clean-up"),
    ];

    /// <summary>Task folders that belong to Windows features (tasks under \Microsoft\ aren't watched at all).</summary>
    private static readonly string[] WindowsTaskFolders = [@"\SoftLanding\", @"\Microsoft\"];

    [GeneratedRegex(@"[-_ ]?\{[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}")]
    private static partial Regex GuidPattern();

    [GeneratedRegex(@"[-_ ]?S-1-5-21(-\d+){3,4}")]
    private static partial Regex SidPattern();

    [GeneratedRegex(@"[-_]\d{8,}")]
    private static partial Regex LongNumberPattern();

    /// <summary>The name without the random IDs Windows and updaters add (GUIDs, account IDs, long numbers).</summary>
    public static string CleanName(string name)
    {
        string clean = LongNumberPattern().Replace(SidPattern().Replace(GuidPattern().Replace(name, ""), ""), "").Trim(' ', '-', '_');
        return clean.Length == 0 ? name : clean;
    }

    public static Explanation Explain(SentinelChange c, ExplainContext? ctx = null)
    {
        ctx ??= ExplainContext.Current;
        string name = CleanName(c.Name);

        switch (c.Kind)
        {
            case WatchKind.Hosts:
                return c.Type == ChangeType.Removed
                    ? new(name, null, Verdict.Normal, "A website redirect was removed from the hosts file.", null)
                    : new(name, "Hosts file (decides where website names lead)", Verdict.Check,
                        "It sends a website name to a different address. Fine if you or an ad blocker added it; otherwise remove it.", null);
            case WatchKind.DefenderExclusion:
                return c.Type == ChangeType.Removed
                    ? new(name, null, Verdict.Normal, "Microsoft Defender scans this again.", null)
                    : new(name, "Microsoft Defender exclusion", Verdict.Check,
                        "Defender no longer scans it. Malware sometimes adds these. Remove it unless you or a program you trust added it.", null);
            case WatchKind.Crash:
                return new(c.Name, c.Detail, c.Type == ChangeType.Removed ? Verdict.Routine : Verdict.Check,
                    c.Type == ChangeType.Removed ? "Windows tidied up an old crash record." : "The Crashes page explains the likely cause and what to do.", null);
            case WatchKind.Privacy:
                return new(c.Name, c.Detail is { Length: > 0 } p ? Shorten(p, ctx) : null, Verdict.Normal,
                    c.Type == ChangeType.Removed ? "Windows cleared this record." : "First time this app used it. Fine if you expected it.", null);
            case WatchKind.App:
                return new(c.Name, c.Detail is { Length: > 0 } pub ? $"From {pub}" : null, Verdict.Normal,
                    c.Type == ChangeType.Removed ? "Uninstalled." : "Installed. Fine if you installed it.", null);
        }

        // Startup entries, services, scheduled tasks and right-click entries: judge by the program they run.
        if (c.Kind == WatchKind.Task && KnownWindowsTasks.FirstOrDefault(k => name.StartsWith(k.Prefix, StringComparison.OrdinalIgnoreCase)) is { Name: not null } known)
            return Windows(known.Name);
        if (c.Kind == WatchKind.Task && WindowsTaskFolders.Any(f => c.Key.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
            return Windows(name);

        string? command = c.Detail;
        string? exe = Program(command, ctx);
        bool removed = c.Type == ChangeType.Removed;

        if (exe is null)
        {
            if (string.IsNullOrWhiteSpace(command))
                return new(name, removed ? null : "No program set", Verdict.Normal,
                    removed ? "Removed. Nothing to do." : "Usually part of uninstalling an app. Nothing to do if you just removed one.", null);
            if (command == "ComHandler")
                return new(name, "Runs a built-in component (no program file)", removed ? Verdict.Normal : Verdict.WorthALook,
                    removed ? "Removed. Nothing to do." : "Check the name if you don't recognise it.", null);
            string? guess = GuessPath(command);
            if (removed) return new(name, guess is null ? null : $"Ran {Shorten(guess, ctx)}", Verdict.Normal, "Removed. Nothing to do.", guess);
            return new(name, guess is null ? null : $"Program not found: {Shorten(guess, ctx)}", Verdict.WorthALook,
                "The program it points to isn't there. Often left behind by an uninstalled app.", guess);
        }

        if (Under(exe, ctx.WindowsDir))
            return Windows(name, exe, removed);

        string? publisher = ctx.Publisher(exe);
        string source = $"{publisher ?? "Unknown publisher"} · {Shorten(exe, ctx)}";
        if (removed) return new(name, source, Verdict.Normal, "Removed. Nothing to do.", exe);

        bool userFolder = Under(exe, ctx.UserProfile);
        bool temp = exe.Contains(@"\Temp\", StringComparison.OrdinalIgnoreCase) || exe.Contains(@"\Downloads\", StringComparison.OrdinalIgnoreCase);
        bool programFiles = ctx.ProgramFiles.Any(p => Under(exe, p));

        if (c.Kind == WatchKind.Service && (temp || userFolder))
            return new(name, source, Verdict.Check, "Services run with full rights, and real installers don't put them in a user, temp or downloads folder.", exe);
        if (temp)
            return new(name, source, Verdict.WorthALook, "It runs from a temp or downloads folder, which installers rarely use.", exe);
        if (publisher is null)
            return new(name, source, Verdict.WorthALook, "The program doesn't name a publisher.", exe);
        if (userFolder)
            return new(name, source, Verdict.Normal, $"Fine if you use {publisher}'s app: many apps (Discord, Spotify, Teams) install into your user folder.", exe);
        if (publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) && programFiles)
            return new(name, source, Verdict.Routine, "A Microsoft program looking after itself.", exe);
        return new(name, source, Verdict.Normal, programFiles ? $"{publisher} installed it with its app." : $"From {publisher}.", exe);

        Explanation Windows(string n, string? program = null, bool gone = false) =>
            new(n, "Built into Windows", Verdict.Routine, gone ? "Windows removed it again." : "Windows does this by itself.", program);
    }

    /// <summary>
    /// Turns the log into rows: a task (or entry) Windows removed and added back in the same check with only a new ID
    /// becomes one "renewed" row.
    /// </summary>
    public static IReadOnlyList<SentinelEntry> Group(IEnumerable<SentinelChange> changes)
    {
        var list = changes.ToList();
        var used = new HashSet<string>();
        var rows = new List<SentinelEntry>();
        foreach (var c in list)
        {
            if (used.Contains(c.Id)) continue;
            if (c.Type is ChangeType.Added or ChangeType.Removed)
            {
                var other = c.Type == ChangeType.Added ? ChangeType.Removed : ChangeType.Added;
                string clean = CleanName(c.Name);
                var pair = list.FirstOrDefault(o => !used.Contains(o.Id) && o.Id != c.Id && o.Type == other && o.Kind == c.Kind
                                                    && Math.Abs((o.Time - c.Time).TotalMinutes) < 1
                                                    && string.Equals(CleanName(o.Name), clean, StringComparison.OrdinalIgnoreCase)
                                                    && !string.Equals(o.Name, c.Name, StringComparison.Ordinal));
                if (pair is not null)
                {
                    var added = c.Type == ChangeType.Added ? c : pair;
                    used.Add(c.Id);
                    used.Add(pair.Id);
                    rows.Add(new SentinelEntry(added, [c, pair], Renewed: true));
                    continue;
                }
            }
            used.Add(c.Id);
            rows.Add(new SentinelEntry(c, [c], Renewed: false));
        }
        return rows;
    }

    /// <summary>The row's verdict: a renewal of a normal entry is routine (nothing really changed).</summary>
    public static Explanation Explain(SentinelEntry e, ExplainContext? ctx = null)
    {
        var x = Explain(e.Change, ctx);
        return e.Renewed && x.Verdict == Verdict.Normal
            ? x with { Verdict = Verdict.Routine, VerdictText = "Replaced by an identical one; only its ID changed." }
            : x;
    }

    public static string VerdictLabel(Verdict v) => v switch
    {
        Verdict.Check => "Check this",
        Verdict.WorthALook => "Worth a look",
        _ => "Normal",
    };

    private static string? Program(string? command, ExplainContext ctx)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string first = command.Split(" | ")[0];   // tasks list several actions with " | "
        return CommandLine.ExtractExecutable(first, ctx.FileExists, []);
    }

    /// <summary>The path a command names even when the file is gone: the quoted part, or up to ".exe".</summary>
    private static string? GuessPath(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string cmd = Environment.ExpandEnvironmentVariables(command.Split(" | ")[0].Trim());
        if (cmd.StartsWith('"')) { int end = cmd.IndexOf('"', 1); return end > 1 ? cmd[1..end] : null; }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? cmd[..(exe + 4)] : null;
    }

    private static bool Under(string path, string folder) =>
        folder.Length > 0 && path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Your user folder\AppData\…" instead of the user's full profile path.</summary>
    private static string Shorten(string path, ExplainContext ctx) =>
        Under(path, ctx.UserProfile) ? "Your user folder" + path[ctx.UserProfile.TrimEnd('\\').Length..] : path;
}
