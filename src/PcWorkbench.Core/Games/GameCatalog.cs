using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PcWorkbench.Core.Games;

/// <summary>
/// Which programs are games: the ones Windows' Game Bar has recognised (GameConfigStore), anything inside a Steam,
/// Epic, GOG, EA, Ubisoft or Xbox game folder, plus the user's own "track this" list, minus their "not a game" list.
/// </summary>
public sealed class GameCatalog
{
    private readonly HashSet<string> _exes = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _folders = [];

    /// <summary>Helpers that live in game folders but aren't the game.</summary>
    private static readonly Regex NotGame = new(
        @"(crash|report|launcher|setup|install|unins|redist|vc_?redist|dxsetup|directx|easyanticheat|battleye|eac_|anticheat|helper|updater|patcher|bootstrap|cefprocess|webhelper|overlay|benchmark)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Full-screen programs that busy the graphics card but aren't games.</summary>
    private static readonly HashSet<string> NeverAuto = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "vivaldi.exe", "vlc.exe", "mpc-hc64.exe", "mpc-hc.exe",
        "mpc-be64.exe", "PotPlayerMini64.exe", "wmplayer.exe", "Video.UI.exe", "Microsoft.Media.Player.exe", "obs64.exe", "explorer.exe",
        "steam.exe", "steamwebhelper.exe", "EpicGamesLauncher.exe", "Blender.exe", "Resolve.exe", "Photoshop.exe", "Premiere Pro.exe",
        "Teams.exe", "ms-teams.exe", "Zoom.exe", "Discord.exe", "Spotify.exe", "PcWorkbench.exe",
    };

    public GameCatalog(IEnumerable<string> exes, IEnumerable<string> folders)
    {
        foreach (var e in exes) _exes.Add(Normalize(e));
        foreach (var f in folders.Select(Normalize).Where(f => f.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase))
            _folders.Add(f.EndsWith('\\') ? f : f + "\\");
    }

    public int Count => _exes.Count + _folders.Count;

    /// <summary>A known game (not counting the user's lists, which <see cref="Decide"/> applies).</summary>
    public bool IsKnown(string path)
    {
        string p = Normalize(path);
        string file = Path.GetFileName(p);
        if (NotGame.IsMatch(Path.GetFileNameWithoutExtension(file))) return false;
        return _exes.Contains(p) || _folders.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Programs that may be picked up as a game when they keep the graphics card busy in full screen.</summary>
    public static bool MayAutoDetect(string path, string? windowsFolder = null)
    {
        windowsFolder ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string p = Normalize(path);
        if (p.StartsWith(Path.TrimEndingDirectorySeparator(windowsFolder) + "\\", StringComparison.OrdinalIgnoreCase)) return false;
        string file = Path.GetFileName(p);
        return !NeverAuto.Contains(file) && !NotGame.IsMatch(Path.GetFileNameWithoutExtension(file));
    }

    public enum Verdict { NotGame, Game, MaybeIfBusy }

    public Verdict Decide(string path, IReadOnlyCollection<string> included, IReadOnlyCollection<string> excluded)
    {
        if (excluded.Contains(path, StringComparer.OrdinalIgnoreCase)) return Verdict.NotGame;
        if (included.Contains(path, StringComparer.OrdinalIgnoreCase)) return Verdict.Game;
        // An entry ending in "\" is a whole game folder.
        if (excluded.Any(e => e.EndsWith('\\') && path.StartsWith(e, StringComparison.OrdinalIgnoreCase))) return Verdict.NotGame;
        if (IsKnown(path)) return Verdict.Game;
        return MayAutoDetect(path) ? Verdict.MaybeIfBusy : Verdict.NotGame;
    }

    /// <summary>"Cyberpunk 2077" from …\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe; else the file's description or name.</summary>
    public static string FriendlyName(string path)
    {
        var m = Regex.Match(path, @"\\(?:steamapps\\common|Epic Games|GOG Games|GOG Galaxy\\Games|XboxGames|EA Games|Ubisoft Game Launcher\\games)\\([^\\]+)\\", RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value;
        try
        {
            if (File.Exists(path))
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                foreach (var name in new[] { info.ProductName, info.FileDescription })
                    if (name is { Length: > 1 and < 50 } n && !n.Contains("Unreal", StringComparison.OrdinalIgnoreCase) && !n.Contains("Unity", StringComparison.OrdinalIgnoreCase)
                        && !n.Equals("BootstrapPackagedGame", StringComparison.OrdinalIgnoreCase))
                        return n.Trim();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return Privacy.PrivacyRadar.TidyExeName(Path.GetFileNameWithoutExtension(path));
    }

    private static string Normalize(string path)
    {
        try { return Path.GetFullPath(path.Trim().Trim('"')); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    // ---- reading what's installed

    internal static string EpicManifests =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");

    /// <summary>Installers, crash reporters, anti-cheat and the like.</summary>
    internal static bool IsHelper(string fileName) => NotGame.IsMatch(fileName);

    /// <summary>Reads this PC's game lists. Read-only; anything unreadable is skipped.</summary>
    public static GameCatalog Load(IReadOnlyList<string>? customFolders = null)
    {
        var exes = new List<string>();
        var folders = new List<string>();
        Try(() => exes.AddRange(GameBarExes()));
        Try(() => folders.AddRange(SteamFolders(SteamRoot())));
        Try(() => folders.AddRange(EpicFolders(EpicManifests)));
        Try(() => folders.AddRange(GogFolders()));
        Try(() =>
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                foreach (var name in new[] { "XboxGames", "Games", @"Program Files\EA Games", @"Program Files (x86)\Ubisoft\Ubisoft Game Launcher\games", @"Program Files\Epic Games" })
                {
                    string f = Path.Combine(d.RootDirectory.FullName, name);
                    if (Directory.Exists(f)) folders.Add(f);
                }
            }
        });
        // Only the games found inside, so an installer in Downloads doesn't count as a game.
        foreach (string f in customFolders ?? []) Try(() => folders.AddRange(InstalledGames.InCustomFolder(f).Select(g => g.Folder!)));
        return new GameCatalog(exes, folders);
    }

    internal static void Try(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { }
    }

    /// <summary>HKCU\System\GameConfigStore\Children\*: MatchedExeFullPath of games the Game Bar has seen.</summary>
    internal static IEnumerable<string> GameBarExes()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
        if (key is null) yield break;
        foreach (var name in key.GetSubKeyNames())
        {
            using var child = key.OpenSubKey(name);
            if (child?.GetValue("MatchedExeFullPath") is string path && path.Length > 3) yield return path;
        }
    }

    internal static string? SteamRoot()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return (key?.GetValue("SteamPath") as string)?.Replace('/', '\\');
    }

    public static IEnumerable<string> SteamFolders(string? steamRoot)
    {
        if (steamRoot is null) return [];
        string vdf = Path.Combine(steamRoot, @"steamapps\libraryfolders.vdf");
        var libraries = new List<string> { steamRoot };
        if (File.Exists(vdf)) libraries.AddRange(ParseSteamLibraries(File.ReadAllText(vdf)));
        return libraries.Distinct(StringComparer.OrdinalIgnoreCase).Select(l => Path.Combine(l, @"steamapps\common"));
    }

    /// <summary>"path"		"D:\\SteamLibrary" lines in libraryfolders.vdf.</summary>
    public static IEnumerable<string> ParseSteamLibraries(string vdf) =>
        Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\"));

    public static IEnumerable<string> EpicFolders(string manifests)
    {
        if (!Directory.Exists(manifests)) yield break;
        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            string? loc = null;
            try { loc = ParseEpicManifest(File.ReadAllText(file)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (loc is not null) yield return loc;
        }
    }

    public static string? ParseEpicManifest(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("InstallLocation", out var l) && l.GetString() is { Length: > 3 } s ? s : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private static IEnumerable<string> GogFolders()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (key is null) yield break;
        foreach (var name in key.GetSubKeyNames())
        {
            using var child = key.OpenSubKey(name);
            if (child?.GetValue("path") is string p && p.Length > 3) yield return p;
        }
    }
}
