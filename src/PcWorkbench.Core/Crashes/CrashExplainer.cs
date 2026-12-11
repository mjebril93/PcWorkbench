namespace PcWorkbench.Core.Crashes;

/// <summary>Repeats of one problem: the same app, or blue screens with the same culprit or stop code.</summary>
public sealed record CrashGroup
{
    public required CrashKind Kind { get; init; }
    public required string Key { get; init; }
    /// <summary>"Steam crashed 4 times", "3 blue screens caused by the NVIDIA graphics driver".</summary>
    public required string Title { get; init; }
    /// <summary>"always in steamclient64.dll", "Stop code VIDEO_TDR_FAILURE (0x116)".</summary>
    public required string Detail { get; init; }
    public required string Meaning { get; init; }
    public required string Advice { get; init; }
    public required IReadOnlyList<CrashRecord> Records { get; init; }
    /// <summary>The driver to update or roll back, when one can be named.</summary>
    public ModuleInfo? Culprit { get; init; }
    public bool CulpritIsGuess { get; init; }

    public int Count => Records.Count;
    public DateTime Last => Records.Max(r => r.Time);
    public DateTime First => Records.Min(r => r.Time);
    public string? DriverSearch => Culprit?.Role == ModuleRole.Driver ? Culprit.DriverSearch : null;
    /// <summary>The newest crash dump that the debugger could look at for a culprit.</summary>
    public string? DumpToAnalyze => Kind == CrashKind.BlueScreen && (Culprit is null || CulpritIsGuess)
        ? Records.Where(r => r.DumpPath is not null).OrderByDescending(r => r.Time).FirstOrDefault()?.DumpPath : null;
}

/// <summary>Counts for the summary cards.</summary>
public sealed record CrashSummary(int BlueScreens, int SuddenRestarts, int GraphicsResets, int AppCrashes, int AppHangs, string Headline)
{
    public int SystemCrashes => BlueScreens + SuddenRestarts;
}

/// <summary>Groups crashes and explains them in plain words.</summary>
public static class CrashExplainer
{
    /// <param name="graphicsDriver">The PC's graphics driver (from <see cref="KnownModules.GraphicsDriverFor"/>), used to
    /// name the likely culprit of graphics stop codes when the crash report itself doesn't.</param>
    public static IReadOnlyList<CrashGroup> Group(IEnumerable<CrashRecord> records, ModuleInfo? graphicsDriver = null)
    {
        var list = records.ToList();
        var groups = new List<CrashGroup>();

        // Blue screens: by named culprit, else by stop code.
        foreach (var g in list.Where(r => r.Kind == CrashKind.BlueScreen)
                     .GroupBy(r => r.Module is { } m ? "m:" + m.ToLowerInvariant() : "c:" + (r.StopCode ?? 0)))
            groups.Add(BlueScreens(g.Key, g.ToList(), graphicsDriver));

        var restarts = list.Where(r => r.Kind == CrashKind.SuddenRestart).ToList();
        if (restarts.Count > 0) groups.Add(SuddenRestarts(restarts));

        var resets = list.Where(r => r.Kind == CrashKind.GraphicsReset).ToList();
        if (resets.Count > 0) groups.Add(GraphicsResets(resets, graphicsDriver));

        foreach (var g in list.Where(r => r.Kind is CrashKind.AppCrash or CrashKind.AppHang)
                     .GroupBy(r => (r.Kind, App: (r.App ?? "").ToLowerInvariant())))
            groups.Add(g.Key.Kind == CrashKind.AppCrash ? AppCrashes(g.ToList()) : AppHangs(g.ToList()));

        // Most serious first, then most recent.
        return groups.OrderBy(g => Rank(g.Kind)).ThenByDescending(g => g.Last).ToList();
    }

    private static int Rank(CrashKind k) => k switch
    {
        CrashKind.BlueScreen => 0, CrashKind.SuddenRestart => 1, CrashKind.GraphicsReset => 2, CrashKind.AppCrash => 3, _ => 4,
    };

    private static CrashGroup BlueScreens(string key, List<CrashRecord> rs, ModuleInfo? graphicsDriver)
    {
        var codes = rs.Where(r => r.StopCode is not null).Select(r => StopCodes.Lookup(r.StopCode!.Value)).DistinctBy(s => s.Code).ToList();
        var main = codes.FirstOrDefault() ?? StopCodes.Lookup(0);
        ModuleInfo? culprit = rs.FirstOrDefault(r => r.Module is not null)?.Module is { } m ? KnownModules.Describe(m) : null;
        bool guess = false;
        if (culprit is null && main.Category == StopCategory.Graphics && graphicsDriver is not null)
        {
            culprit = graphicsDriver;
            guess = true;
        }

        string n = Times(rs.Count, "blue screen");
        string title = culprit is not null && culprit.Role != ModuleRole.Windows
            ? $"{Capital(n)} {(guess ? "probably caused" : "caused")} by {culprit.Friendly}"
            : culprit is not null
                ? $"{Capital(n)} in {culprit.Friendly}"
                : $"{Capital(n)}: {Lower(FirstSentence(main.Meaning))}";
        string detail = codes.Count == 0 ? "Stop code unknown"
            : "Stop code " + string.Join(", ", codes.Select(c => StopCodes.IsKnown(c.Code) ? $"{c.Name} ({c.Hex})" : c.Hex));
        if (culprit is not null && culprit.Role != ModuleRole.Windows && !guess) detail += $" · {culprit.File}";

        string meaning = main.Meaning + (culprit?.Role == ModuleRole.Windows
            ? " Windows itself is where the problem was noticed, not usually the cause: a driver or faulty memory usually is."
            : "");
        string advice = culprit switch
        {
            { Role: ModuleRole.Driver, IsGraphics: true } => "Update the graphics driver on the Drivers page (or from the maker's app), or roll it back if this started after an update. Remove any graphics card overclock.",
            { Role: ModuleRole.Driver, DriverSearch: not null } => $"Update or roll back {culprit.Friendly} on the Drivers page.",
            { Role: ModuleRole.Driver } => $"Update or remove the program that installed {culprit.File}.",
            { Role: ModuleRole.Security } => $"Update {culprit.Friendly}, or uninstall it if the crashes continue.",
            _ => StopCodes.Advice(main.Category),
        };
        return new CrashGroup
        {
            Kind = CrashKind.BlueScreen, Key = "bsod|" + key, Title = title, Detail = detail, Meaning = meaning, Advice = advice,
            Records = Newest(rs), Culprit = culprit, CulpritIsGuess = guess,
        };
    }

    private static CrashGroup SuddenRestarts(List<CrashRecord> rs)
    {
        int button = rs.Count(r => r.PowerButton);
        string detail = button == rs.Count ? "The power button was held down to turn it off"
            : button > 0 ? $"The power button was held down {Times(button, "time")}" : "Windows didn't get to shut down";
        return new CrashGroup
        {
            Kind = CrashKind.SuddenRestart, Key = "restart", Title = $"{Capital(Times(rs.Count, "sudden restart"))} or power loss" + (rs.Count == 1 ? "" : "es"),
            Detail = detail,
            Meaning = button > 0
                ? "The PC was turned off by holding the power button, usually because it had frozen."
                : "The PC lost power or restarted without warning: a power cut, a loose cable, an overloaded power supply, or a freeze so hard that Windows couldn't save a crash report.",
            Advice = button > 0
                ? "If it froze, look for blue screens or graphics resets around the same time, and check temperatures on the Hardware monitor."
                : "If it wasn't a power cut, check temperatures on the Hardware monitor and remove any overclock. Restarts under heavy load (games) often point to the power supply.",
            Records = Newest(rs),
        };
    }

    private static CrashGroup GraphicsResets(List<CrashRecord> rs, ModuleInfo? graphicsDriver)
    {
        string who = graphicsDriver?.Friendly ?? "the graphics driver";
        return new CrashGroup
        {
            Kind = CrashKind.GraphicsReset, Key = "gpu-reset",
            Title = $"{Capital(who)} stopped responding {Times(rs.Count, "time")}",
            Detail = "Windows restarted it each time (the screen may have flickered or gone black)",
            Meaning = "The graphics card took too long to answer, so Windows reset its driver instead of crashing. Games may have closed.",
            Advice = "Update the graphics driver, or roll it back if this started after an update. Remove any graphics card overclock and check its temperature on the Hardware monitor.",
            Records = Newest(rs), Culprit = graphicsDriver, CulpritIsGuess = true,
        };
    }

    private static CrashGroup AppCrashes(List<CrashRecord> rs)
    {
        string app = rs.Select(r => r.AppName).FirstOrDefault(n => n is not null) ?? rs[0].DisplayApp;
        string exe = rs[0].App ?? "";
        var modules = rs.Where(r => r.Module is not null).GroupBy(r => r.Module!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ToList();
        var top = modules.FirstOrDefault();
        bool always = top is not null && top.Count() == rs.Count;
        bool mostly = top is not null && !always && top.Count() * 2 > rs.Count;
        string? where = top?.Key;
        bool ownCode = where is not null && Path.GetFileNameWithoutExtension(where).Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase);
        var info = where is not null ? KnownModules.Describe(where) : null;

        string detail = top is null ? "Windows didn't record where"
            : rs.Count == 1 ? $"in {where}"
            : always ? $"always in {where}"
            : mostly ? $"mostly in {where}"
            : "in different places each time";
        if (info is not null && info.Role != ModuleRole.Unknown && (always || mostly || rs.Count == 1)) detail += $" ({info.Friendly})";

        var exceptions = rs.Select(r => KnownModules.ExceptionMeaning(r.ExceptionCode)).Where(e => e is not null).Distinct().ToList();
        string why = exceptions.Count == 1 ? $" Each time {exceptions[0]}." : "";

        string meaning, advice;
        ModuleInfo? culprit = null;
        if (top is null || !(always || mostly || rs.Count == 1))
        {
            meaning = $"{app} closed unexpectedly.{why}";
            advice = "Update the app. If it keeps happening, reinstall it.";
        }
        else if (ownCode)
        {
            meaning = $"The crash was in {app}'s own code, so it's most likely a bug in the app.{why}";
            advice = "Update the app, or reinstall it if it's already up to date.";
        }
        else switch (info!.Role)
        {
            case ModuleRole.Driver when info.IsGraphics:
                culprit = info;
                meaning = $"{app} crashed inside {info.Friendly}.{why}";
                advice = "Update the graphics driver, or roll it back if this started after an update.";
                break;
            case ModuleRole.Overlay:
                meaning = $"{app} crashed inside {info.Friendly}, which draws on top of games.{why}";
                advice = $"Turn off {info.Friendly} for this app and see if the crashes stop.";
                break;
            case ModuleRole.Security:
                meaning = $"{app} crashed inside {info.Friendly}.{why}";
                advice = $"Update {info.Friendly}, or add an exception for {app}.";
                break;
            case ModuleRole.Windows:
                meaning = $"{app} crashed inside {info.Friendly}. That's where the error surfaced; the cause is usually the app itself.{why}";
                advice = "Update the app, and run Windows Update. If it keeps happening, reinstall the app.";
                break;
            default:
                meaning = $"{app} crashed inside {where}, a part it loads.{why}";
                advice = "Update the app. If the file belongs to another program (a plug-in or add-on), update or remove that program.";
                break;
        }

        return new CrashGroup
        {
            Kind = CrashKind.AppCrash, Key = "app|" + exe.ToLowerInvariant(),
            Title = $"{app} crashed {Times(rs.Count, "time")}", Detail = detail, Meaning = meaning, Advice = advice,
            Records = Newest(rs), Culprit = culprit,
        };
    }

    private static CrashGroup AppHangs(List<CrashRecord> rs)
    {
        string app = rs.Select(r => r.AppName).FirstOrDefault(n => n is not null) ?? rs[0].DisplayApp;
        return new CrashGroup
        {
            Kind = CrashKind.AppHang, Key = "hang|" + (rs[0].App ?? "").ToLowerInvariant(),
            Title = $"{app} stopped responding {Times(rs.Count, "time")}",
            Detail = "and was closed",
            Meaning = $"{app} froze and was closed, by you or by Windows.",
            Advice = "Update the app. If it freezes while saving or loading, check Drive health; if it freezes under load, check the Processes page for what else was busy.",
            Records = Newest(rs),
        };
    }

    /// <summary>Counts for the cards and the one-line headline, e.g. "3 crashes this week, all caused by the NVIDIA graphics driver (nvlddmkm.sys)".</summary>
    public static CrashSummary Summarize(IEnumerable<CrashRecord> records, string periodText, ModuleInfo? graphicsDriver = null)
    {
        var list = records.ToList();
        int bsod = list.Count(r => r.Kind == CrashKind.BlueScreen);
        int restarts = list.Count(r => r.Kind == CrashKind.SuddenRestart);
        int resets = list.Count(r => r.Kind == CrashKind.GraphicsReset);
        int apps = list.Count(r => r.Kind == CrashKind.AppCrash);
        int hangs = list.Count(r => r.Kind == CrashKind.AppHang);

        string headline;
        if (bsod > 0)
        {
            var groups = Group(list.Where(r => r.Kind == CrashKind.BlueScreen), graphicsDriver);
            var byCulprit = groups.Where(g => g.Culprit is not null && g.Culprit.Role != ModuleRole.Windows)
                .GroupBy(g => g.Culprit!.Friendly).Select(g => (Culprit: g.First().Culprit!, Count: g.Sum(x => x.Count), Guess: g.All(x => x.CulpritIsGuess)))
                .OrderByDescending(x => x.Count).FirstOrDefault();
            headline = $"{Times(bsod, "blue screen")} {periodText}";
            if (byCulprit.Culprit is not null && byCulprit.Count * 2 > bsod)
            {
                string all = byCulprit.Count == bsod ? (bsod == 1 ? "" : "all ") : "most ";
                string file = byCulprit.Guess ? "" : $" ({byCulprit.Culprit.File})";
                headline += $", {all}{(byCulprit.Guess ? "probably caused" : "caused")} by {byCulprit.Culprit.Friendly}{file}";
            }
            else if (groups.Count == 1)
            {
                headline += $": {StopCodes.Lookup(groups[0].Records[0].StopCode ?? 0).Name}";
            }
        }
        else if (restarts > 0)
        {
            headline = $"No blue screens {periodText}, but {Times(restarts, "sudden restart")}";
        }
        else if (resets > 0)
        {
            headline = $"No blue screens {periodText}. The graphics driver reset itself {Times(resets, "time")}";
        }
        else if (apps + hangs > 0)
        {
            var top = list.Where(r => r.Kind is CrashKind.AppCrash or CrashKind.AppHang)
                .GroupBy(r => r.DisplayApp).OrderByDescending(g => g.Count()).First();
            headline = $"No blue screens {periodText}. {Times(apps + hangs, "app crash", "app crashes")}" +
                       (top.Count() > 1 ? $", mostly {top.Key} ({top.Count()})" : "");
        }
        else
        {
            headline = $"No crashes {periodText}";
        }
        return new CrashSummary(bsod, restarts, resets, apps, hangs, headline + ".");
    }

    /// <summary>"1 time", "3 times"; "1 blue screen", "2 blue screens".</summary>
    public static string Times(int n, string one, string? many = null) => n == 1 ? $"1 {one}" : $"{n} {many ?? one + "s"}";

    private static IReadOnlyList<CrashRecord> Newest(List<CrashRecord> rs) => rs.OrderByDescending(r => r.Time).ToList();
    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    private static string FirstSentence(string s) => s.IndexOf(". ", StringComparison.Ordinal) is var i and > 0 ? s[..i] : s;
    private static string Lower(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..].TrimEnd('.');
}
