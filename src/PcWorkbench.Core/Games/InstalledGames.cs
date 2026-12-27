using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PcWorkbench.Core.Games;

/// <summary>A game found on this PC. <paramref name="Folder"/> is null for a single program (then <paramref name="Exe"/> is set).</summary>
public sealed record InstalledGame(string Name, string Source, string? Folder, string? Exe, string? Image = null, long? SizeBytes = null, DateTime? LastPlayed = null)
{
    /// <summary>What the "not a game" list stores: the folder with a trailing "\", or the program.</summary>
    public string Key => Folder is not null ? Folder.TrimEnd('\\') + "\\" : Exe!;

    public bool Owns(string programPath) => Folder is not null
        ? programPath.StartsWith(Key, StringComparison.OrdinalIgnoreCase)
        : programPath.Equals(Exe, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A card on the Game reports page: a game and its sessions, newest first.</summary>
public sealed record GameEntry(InstalledGame Game, IReadOnlyList<GameReport> Reports, bool Installed)
{
    public DateTime? LastPlayed => Reports.Count > 0 && (Game.LastPlayed is not { } p || Reports[0].Start > p) ? Reports[0].Start : Game.LastPlayed;
}

/// <summary>Where to look. Filled from this PC by <see cref="FromThisPc"/>; tests use scratch folders.</summary>
public sealed record GamePlaces
{
    public string? SteamRoot { get; init; }
    public string? EpicManifests { get; init; }
    public IReadOnlyList<(string Name, string Folder, string? Exe)> Gog { get; init; } = [];
    /// <summary>Folders whose subfolders are games, and what to call where they came from.</summary>
    public IReadOnlyList<(string Folder, string Source)> GameFolders { get; init; } = [];
    /// <summary>Folders the user added.</summary>
    public IReadOnlyList<string> CustomFolders { get; init; } = [];
    /// <summary>Single programs: ones Windows' Game Bar has seen, and ones the user added.</summary>
    public IReadOnlyList<string> SeenPrograms { get; init; } = [];
    public IReadOnlyList<string> AddedPrograms { get; init; } = [];

    public static GamePlaces FromThisPc(IReadOnlyList<string> added, IReadOnlyList<string>? customFolders = null)
    {
        var gog = new List<(string, string, string?)>();
        var folders = new List<(string, string)>();
        var seen = new List<string>();
        GameCatalog.Try(() => gog.AddRange(GogGames()));
        GameCatalog.Try(() =>
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                foreach (var (name, source) in new[] { ("XboxGames", "Xbox"), (@"Program Files\EA Games", "EA"), (@"Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games", "Ubisoft"), ("Games", "Games folder") })
                    folders.Add((Path.Combine(d.RootDirectory.FullName, name), source));
        });
        GameCatalog.Try(() => seen.AddRange(GameCatalog.GameBarExes()));
        return new GamePlaces
        {
            SteamRoot = GameCatalog.SteamRoot(),
            EpicManifests = GameCatalog.EpicManifests,
            Gog = gog, GameFolders = folders, SeenPrograms = seen, AddedPrograms = added, CustomFolders = customFolders ?? [],
        };
    }

    private static IEnumerable<(string, string, string?)> GogGames()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        foreach (var id in key?.GetSubKeyNames() ?? [])
        {
            using var child = key!.OpenSubKey(id);
            // Extras and DLC name the game they depend on.
            if (child?.GetValue("path") is string { Length: > 3 } path && child.GetValue("gameName") is string name && child.GetValue("dependsOn") is not string { Length: > 0 })
                yield return (name, path, child.GetValue("exe") as string);
        }
    }
}

/// <summary>Finds installed games. Only reads; anything unreadable is skipped.</summary>
public static class InstalledGames
{
    // Steam also installs tools: shared files, SteamVR, Wallpaper Engine, Fences.
    private static readonly HashSet<string> SteamTools = ["228980", "250820", "431960", "607380", "3165690"];
    private static readonly Regex SteamToolNames = new(@"^(Proton |Steam Linux Runtime|Steamworks |Fences)|( Dedicated Server| SDK)$", RegexOptions.IgnoreCase);
    private static readonly HashSet<string> Runtimes = new(StringComparer.OrdinalIgnoreCase) { "java.exe", "javaw.exe" };
    private static readonly string[] Launchers = ["EA Games", "Epic Games", "GOG Games", "XboxGames"];

    public static IReadOnlyList<InstalledGame> Scan(GamePlaces places, CancellationToken ct = default)
    {
        var games = new List<InstalledGame>();
        void Add(IEnumerable<InstalledGame> source) => GameCatalog.Try(() =>
        {
            foreach (var g in source)
            {
                ct.ThrowIfCancellationRequested();
                if (!games.Any(x => x.Key.Equals(g.Key, StringComparison.OrdinalIgnoreCase) || (g.Folder is null && x.Owns(g.Exe!)))) games.Add(g);
            }
        });
        Add(Steam(places.SteamRoot));
        Add(Epic(places.EpicManifests));
        Add(places.Gog.Where(g => Directory.Exists(g.Folder)).Select(g => new InstalledGame(g.Name, "GOG", Full(g.Folder), g.Exe is { } e && File.Exists(e) ? e : MainProgram(g.Folder))));
        foreach (var (folder, source) in places.GameFolders) Add(InFolder(folder, source));
        foreach (string folder in places.CustomFolders)
            Add(InCustomFolder(folder).Where(g => !games.Any(x => x.Folder is not null && Overlap(x.Key, g.Key))).ToList());
        Add(places.AddedPrograms.Where(File.Exists).Select(p => Single(p, "Added by you")));
        Add(places.SeenPrograms.Where(p => File.Exists(p) && !Runtimes.Contains(Path.GetFileName(p)) && GameCatalog.MayAutoDetect(p)
            && !p.Contains(@"\oculus-client\", StringComparison.OrdinalIgnoreCase)).Select(p => Single(p, "Seen by Windows")));
        return games;
    }

    private static InstalledGame Single(string exe, string source) => new(GameCatalog.FriendlyName(exe), source, null, Full(exe));

    /// <summary>Puts every report with its game. Programs that were played but aren't among the found games get a card too.</summary>
    public static IReadOnlyList<GameEntry> WithReports(IReadOnlyList<InstalledGame> games, IReadOnlyList<GameReport> reports, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        // The deepest folder wins, should one game's folder be inside another's.
        InstalledGame? Owner(string path) => games.Where(g => g.Owns(path)).MaxBy(g => g.Key.Length);
        var grouped = reports.Select(r => (Report: r, Game: Owner(r.Path))).ToList();
        var known = games.Select(g => new GameEntry(g, grouped.Where(x => x.Game == g).Select(x => x.Report).OrderByDescending(r => r.Start).ToList(), true));
        var others = grouped.Where(x => x.Game is null).GroupBy(x => x.Report.Path, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var list = g.Select(x => x.Report).OrderByDescending(r => r.Start).ToList();
            bool here = exists(g.Key);
            return new GameEntry(new InstalledGame(list[0].Name, here ? "On this PC" : "Not installed now", null, g.Key), list, here);
        });
        return known.Concat(others)
            .OrderByDescending(e => e.LastPlayed ?? DateTime.MinValue).ThenBy(e => e.Game.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---- Steam

    private static IEnumerable<InstalledGame> Steam(string? root)
    {
        foreach (string common in GameCatalog.SteamFolders(root))
        {
            string apps = Path.GetDirectoryName(common)!;
            if (!Directory.Exists(apps)) continue;
            foreach (string file in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (ParseSteamManifest(text, common) is not { } m || !Directory.Exists(m.Game.Folder)) continue;
                yield return m.Game with { Exe = MainProgram(m.Game.Folder!), Image = SteamImage(root!, m.AppId) };
            }
        }
    }

    /// <summary>One appmanifest_*.acf; null for tools and for games that aren't fully installed.</summary>
    public static (string AppId, InstalledGame Game)? ParseSteamManifest(string acf, string commonFolder)
    {
        string? Value(string key) => Regex.Match(acf, $"\"{key}\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase) is { Success: true } m
            ? Regex.Unescape(m.Groups[1].Value) : null;
        string? id = Value("appid"), name = Value("name"), dir = Value("installdir");
        if (id is null || !id.All(char.IsAsciiDigit) || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir)) return null;
        if (SteamTools.Contains(id) || SteamToolNames.IsMatch(name)) return null;
        if (!int.TryParse(Value("StateFlags"), out int state) || (state & 4) == 0) return null; // 4 = installed (6 = update waiting)
        long? size = long.TryParse(Value("SizeOnDisk"), out long s) && s > 0 ? s : null;
        DateTime? played = long.TryParse(Value("LastPlayed"), out long t) && t > 0 && t < 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime : null;
        return (id, new InstalledGame(name.Trim(), "Steam", Full(Path.Combine(commonFolder, dir)), null, null, size, played));
    }

    /// <summary>The wide picture Steam already keeps on this PC. Newer Steam versions put it in a subfolder.</summary>
    public static string? SteamImage(string steamRoot, string appId)
    {
        try
        {
            string dir = Path.Combine(steamRoot, @"appcache\librarycache", appId);
            if (Directory.Exists(dir))
                foreach (string name in new[] { "library_header.jpg", "header.jpg" })
                    if (Directory.EnumerateFiles(dir, name, SearchOption.AllDirectories).FirstOrDefault() is { } f) return f;
            string old = Path.Combine(steamRoot, @"appcache\librarycache", appId + "_header.jpg");
            return File.Exists(old) ? old : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- Epic

    private static IEnumerable<InstalledGame> Epic(string? manifests)
    {
        if (manifests is null || !Directory.Exists(manifests)) yield break;
        foreach (string file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            InstalledGame? g = null;
            try { g = ParseEpicManifest(File.ReadAllText(file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (g is not null && Directory.Exists(g.Folder)) yield return g with { Exe = g.Exe is { } e && File.Exists(e) ? e : MainProgram(g.Folder!) };
        }
    }

    public static InstalledGame? ParseEpicManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? Text(string key) => r.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
            if (Text("DisplayName") is not { } name || Text("InstallLocation") is not { Length: > 3 } folder) return null;
            if (r.TryGetProperty("bIsIncompleteInstall", out var part) && part.ValueKind == JsonValueKind.True) return null;
            // Unreal Engine and its plugins are in the same list; add-ons too.
            if (r.TryGetProperty("AppCategories", out var c) && c.ValueKind == JsonValueKind.Array && c.GetArrayLength() > 0
                && !c.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && x.GetString() == "games")) return null;
            long? size = r.TryGetProperty("InstallSize", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out long n) && n > 0 ? n : null;
            return new InstalledGame(name, "Epic", Full(folder), Text("LaunchExecutable") is { } exe ? Full(Path.Combine(folder, exe)) : null, null, size);
        }
        catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
    }

    // ---- folders of games

    private static IEnumerable<InstalledGame> InFolder(string folder, string source)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (string dir in Directory.EnumerateDirectories(folder))
        {
            string name = Path.GetFileName(dir);
            if (Launchers.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var g in InFolder(dir, source)) yield return g;
                continue;
            }
            if (MainProgram(dir) is { } exe) yield return new InstalledGame(TidyFolderName(name), source, Full(dir), exe);
        }
    }

    private static bool Overlap(string a, string b) => a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);

    /// <summary>A folder the user added: one game when its program is right inside, else a folder of games.</summary>
    public static IEnumerable<InstalledGame> InCustomFolder(string folder, IReadOnlyCollection<string>? mixedFolders = null)
    {
        const string source = "Your folder";
        if (!Directory.Exists(folder)) return [];
        // Downloads and the like hold loose installers next to games.
        bool mixed = (mixedFolders ?? MixedFolders).Contains(Full(folder), StringComparer.OrdinalIgnoreCase);
        if (!mixed && HasProgram(folder) && MainProgram(folder) is { } exe)
            return [new InstalledGame(TidyFolderName(Path.GetFileName(Full(folder))), source, Full(folder), exe)];
        return InFolder(folder, source);
    }

    private static bool HasProgram(string folder)
    {
        try { return Directory.EnumerateFiles(folder, "*.exe").Any(f => !GameCatalog.IsHelper(Path.GetFileName(f))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Known(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    private static string[] MixedFolders =>
        [Path.Combine(Known(Environment.SpecialFolder.UserProfile), "Downloads"), Known(Environment.SpecialFolder.DesktopDirectory), Known(Environment.SpecialFolder.MyDocuments)];

    /// <summary>Why a folder can't be added (a whole drive, Windows, Program Files…), or null when it can.</summary>
    public static string? WhyNotFolder(string folder)
    {
        string f = Full(folder);
        if (Path.GetPathRoot(f) is { } root && f.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "That's a whole drive. Pick the folder on it that holds your games.";
        string windows = Known(Environment.SpecialFolder.Windows);
        if (f.Equals(windows, StringComparison.OrdinalIgnoreCase) || f.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
            return "That folder belongs to Windows. Pick the folder that holds your games.";
        string[] broad = [Known(Environment.SpecialFolder.ProgramFiles), Known(Environment.SpecialFolder.ProgramFilesX86), Known(Environment.SpecialFolder.CommonApplicationData),
            Known(Environment.SpecialFolder.UserProfile), Path.GetDirectoryName(Known(Environment.SpecialFolder.UserProfile)) ?? "",
            Known(Environment.SpecialFolder.LocalApplicationData), Known(Environment.SpecialFolder.ApplicationData)];
        return broad.Contains(f, StringComparer.OrdinalIgnoreCase)
            ? "That folder holds all kinds of programs, not just games. Pick the folder inside it that holds your games." : null;
    }

    /// <summary>"My.Little.Universe.v1.5.0" → "My Little Universe".</summary>
    public static string TidyFolderName(string name)
    {
        string s = Regex.Replace(name, @"[\s._-]+v\d.*$", "", RegexOptions.IgnoreCase);
        if (!s.Contains(' ')) s = s.Replace('.', ' ').Replace('_', ' ');
        s = s.Trim();
        return s.Length == 0 ? name : s;
    }

    /// <summary>The game's most likely program: the largest one nearest the top of its folder, leaving out installers and helpers.</summary>
    public static string? MainProgram(string folder)
    {
        var level = new List<string> { folder };
        int looked = 0;
        for (int depth = 0; depth <= 5 && level.Count > 0; depth++)
        {
            var next = new List<string>();
            FileInfo? best = null;
            foreach (string dir in level)
            {
                if (++looked > 500) return best?.FullName;
                try
                {
                    var info = new DirectoryInfo(dir);
                    if (depth > 0 && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    foreach (var f in info.EnumerateFiles("*.exe"))
                        if (!GameCatalog.IsHelper(f.Name) && (best is null || f.Length > best.Length)) best = f;
                    next.AddRange(info.EnumerateDirectories().Where(d => !d.Name.StartsWith('_') && !GameCatalog.IsHelper(d.Name)).Select(d => d.FullName));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            if (best is not null) return best.FullName;
            level = next;
        }
        return null;
    }

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
