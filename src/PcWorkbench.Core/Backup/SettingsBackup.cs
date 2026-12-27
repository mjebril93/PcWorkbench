using System.IO.Compression;
using System.Text.Json;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.Core.Backup;

/// <summary>Where PcWorkbench keeps what a backup holds.</summary>
public sealed record BackupPlaces(string SettingsFolder, string DataFolder, string MouseFolder);

/// <summary>What a backup file holds, to show before loading it.</summary>
public sealed record BackupInfo(DateTime Created, string? PcName, string? AppVersion, int Profiles, int Macros, int Reports, int Pictures);

/// <summary>
/// One file with PcWorkbench's settings, mouse profiles and macros, and games (reports, names, pictures). Leaves out
/// what belongs to one PC: undo lists for Windows changes, phone pairings, monitoring history and AI downloads.
/// A file is checked completely before anything is written, and only ever writes to PcWorkbench's own files.
/// </summary>
public static class SettingsBackup
{
    public const string Extension = ".pcwbackup";
    private const int Format = 1, MaxEntries = 5000;
    private const long MaxEntryBytes = 64L << 20, MaxTotalBytes = 256L << 20;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private sealed record Manifest(int Format, DateTime Created, string? PcName, string? AppVersion);

    /// <summary>The backup's content after checking: entry name to bytes, only names this class writes itself.</summary>
    private sealed record Content(Manifest Manifest, Dictionary<string, byte[]> Files)
    {
        public IEnumerable<string> In(string folder) => Files.Keys.Where(k => k.StartsWith(folder, StringComparison.Ordinal));
    }

    private const string SettingsEntry = "settings.json", GamesEntry = "games.json", PicturesFolder = "game-pictures/",
        MouseSettingsEntry = "mouse/settings.json", MappingsEntry = "mouse/mappings.json", MacrosFolder = "mouse/Macros/", ProfilesFolder = "mouse/Profiles/";

    // ---- save

    public static void Save(string file, BackupPlaces places, string? pcName, string? appVersion, DateTime now)
    {
        string tmp = file + ".tmp";
        try
        {
            using (var zip = new ZipArchive(File.Create(tmp), ZipArchiveMode.Create))
            {
                Write(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(new Manifest(Format, now, pcName, appVersion), Json));
                foreach (var (entry, path) in Files(places)) Write(zip, entry, File.ReadAllBytes(path));
            }
            File.Move(tmp, file, overwrite: true);
        }
        catch
        {
            File.Delete(tmp);
            throw;
        }
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        using var s = zip.CreateEntry(name).Open();
        s.Write(bytes);
    }

    private static IEnumerable<(string Entry, string Path)> Files(BackupPlaces p)
    {
        (string Entry, string Path)[] single =
        [
            (SettingsEntry, Path.Combine(p.SettingsFolder, "settings.json")), (GamesEntry, Path.Combine(p.DataFolder, "games.json")),
            (MouseSettingsEntry, Path.Combine(p.MouseFolder, "settings.json")), (MappingsEntry, Path.Combine(p.MouseFolder, "mappings.json")),
        ];
        (string Entry, string Folder, string Pattern)[] many =
        [
            (PicturesFolder, Path.Combine(p.DataFolder, "game-pictures"), "*.png"),
            (MacrosFolder, Path.Combine(p.MouseFolder, "Macros"), "*.json"), (ProfilesFolder, Path.Combine(p.MouseFolder, "Profiles"), "*.json"),
        ];
        return single.Where(s => File.Exists(s.Path))
            .Concat(many.Where(m => Directory.Exists(m.Folder)).SelectMany(m => Directory.EnumerateFiles(m.Folder, m.Pattern).Select(f => (m.Entry + Path.GetFileName(f), f))));
    }

    // ---- read

    /// <summary>Checks the whole file. Throws <see cref="InvalidDataException"/> with a message for the user when it can't be used.</summary>
    public static BackupInfo Read(string file)
    {
        var c = Open(file);
        int reports = c.Files.TryGetValue(GamesEntry, out var g) ? Parse<List<GameReport>>(g).Count : 0;
        return new BackupInfo(c.Manifest.Created, c.Manifest.PcName, c.Manifest.AppVersion, c.In(ProfilesFolder).Count(), c.In(MacrosFolder).Count(), reports, c.In(PicturesFolder).Count());
    }

    private static Content Open(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            if (zip.Entries.Count > MaxEntries) throw new InvalidDataException("This backup file is damaged.");
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            Manifest? manifest = null;
            long total = 0;
            foreach (var e in zip.Entries)
            {
                if (e.FullName != "manifest.json" && !IsKnown(e.FullName)) continue;   // never touches names it doesn't know
                byte[] bytes = ReadEntry(e);
                if ((total += bytes.Length) > MaxTotalBytes) throw new InvalidDataException("This backup file is too large to be right.");
                if (e.FullName == "manifest.json") manifest = Parse<Manifest>(bytes);
                else files[e.FullName] = bytes;
            }
            if (manifest is null) throw new InvalidDataException("This isn't a PcWorkbench backup.");
            if (manifest.Format > Format) throw new InvalidDataException("This backup was made by a newer PcWorkbench. Update this one first.");
            foreach (var (name, bytes) in files)
            {
                if (name == SettingsEntry) _ = Parse<AppSettings>(bytes);
                else if (name == GamesEntry) _ = Parse<List<GameReport>>(bytes);
                else if (name.EndsWith(".json", StringComparison.Ordinal))
                {
                    if (Parse<JsonElement>(bytes).ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) throw new InvalidDataException("This backup file is damaged.");
                }
                else if (!bytes.AsSpan().StartsWith<byte>([0x89, (byte)'P', (byte)'N', (byte)'G'])) throw new InvalidDataException("This backup file is damaged.");
            }
            return new Content(manifest, files);
        }
        catch (InvalidDataException e) when (e.Message.StartsWith("This ", StringComparison.Ordinal)) { throw; }
        catch (Exception e) when (e is InvalidDataException or JsonException or NotSupportedException) { throw new InvalidDataException("This isn't a PcWorkbench backup, or it's damaged.", e); }
    }

    private static byte[] ReadEntry(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var m = new MemoryStream();
        byte[] buffer = new byte[81920];
        for (int n; (n = s.Read(buffer)) > 0;)
        {
            m.Write(buffer, 0, n);
            if (m.Length > MaxEntryBytes) throw new InvalidDataException("This backup file is too large to be right.");
        }
        return m.ToArray();
    }

    private static bool IsKnown(string entry)
    {
        if (entry is SettingsEntry or GamesEntry or MouseSettingsEntry or MappingsEntry) return true;
        foreach (var (folder, ext) in new[] { (PicturesFolder, ".png"), (MacrosFolder, ".json"), (ProfilesFolder, ".json") })
            if (entry.StartsWith(folder, StringComparison.Ordinal))
            {
                string name = entry[folder.Length..];
                return name.Length is > 0 and < 150 && name.EndsWith(ext, StringComparison.Ordinal) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                    && name == name.Trim() && !name.StartsWith('.');
            }
        return false;
    }

    private static T Parse<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes.AsSpan().StartsWith<byte>([0xEF, 0xBB, 0xBF]) ? bytes.AsSpan(3) : bytes)
        ?? throw new InvalidDataException("This backup file is damaged.");

    // ---- load

    /// <summary>
    /// Loads a backup. Normally it adds to what's here: settings come from the backup, games and mouse profiles are
    /// combined (the backup wins). <paramref name="exact"/> puts everything back as it was in the file, for undo.
    /// Only while no other part of PcWorkbench has these files loaded: at start-up.
    /// </summary>
    public static void Load(string file, BackupPlaces places, bool exact)
    {
        var c = Open(file);
        string settingsPath = Path.Combine(places.SettingsFolder, "settings.json"), gamesPath = Path.Combine(places.DataFolder, "games.json");

        // Work everything out first, then write.
        var write = new List<(string Path, byte[] Bytes)>();
        if (c.Files.TryGetValue(SettingsEntry, out var s))
            write.Add((settingsPath, exact ? s : JsonSerializer.SerializeToUtf8Bytes(Combine(TryRead<AppSettings>(settingsPath) ?? new(), Parse<AppSettings>(s)), Json)));
        if (c.Files.TryGetValue(GamesEntry, out var g))
            write.Add((gamesPath, exact ? g : JsonSerializer.SerializeToUtf8Bytes(Combine(TryRead<List<GameReport>>(gamesPath) ?? [], Parse<List<GameReport>>(g)))));
        if (c.Files.TryGetValue(MouseSettingsEntry, out var ms)) write.Add((Path.Combine(places.MouseFolder, "settings.json"), ms));
        if (c.Files.TryGetValue(MappingsEntry, out var mm)) write.Add((Path.Combine(places.MouseFolder, "mappings.json"), mm));
        foreach (var (folder, target) in new[] { (PicturesFolder, Path.Combine(places.DataFolder, "game-pictures")),
                     (MacrosFolder, Path.Combine(places.MouseFolder, "Macros")), (ProfilesFolder, Path.Combine(places.MouseFolder, "Profiles")) })
            write.AddRange(c.In(folder).Select(k => (Path.Combine(target, k[folder.Length..]), c.Files[k])));

        foreach (var (path, bytes) in write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, overwrite: true);
        }
        if (!exact) return;
        // Undo also takes away what loading the backup added.
        var kept = write.Select(w => w.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, path) in Files(places).ToList())
            if (!kept.Contains(path)) File.Delete(path);
    }

    private static T? TryRead<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(path)) : null; }
        catch (JsonException) { return null; }
    }

    /// <summary>The backup's preferences, with what belongs to this PC kept as it is here.</summary>
    public static AppSettings Combine(AppSettings here, AppSettings backup)
    {
        var s = backup.Clone();
        // What this copy has already seen or told about.
        s.TrayHintShown = here.TrayHintShown;
        s.CoolingAlertShown = here.CoolingAlertShown;
        s.BlueScreenSeen = here.BlueScreenSeen;
        s.BootSeen = here.BootSeen;
        s.BootAlertShown = here.BootAlertShown;
        s.WeeklySummaryShown = here.WeeklySummaryShown;
        s.LowSpaceTold = here.LowSpaceTold ?? [];
        s.UpdateLastCheck = here.UpdateLastCheck;
        s.UpdateNotified = here.UpdateNotified;
        // Needs a download, and opens this PC to the home network: both stay a choice made on each PC.
        s.AiModel = here.AiModel;
        s.RemoteEnabled = here.RemoteEnabled;

        s.JunkMinAgeDays = Math.Clamp(s.JunkMinAgeDays, 1, 90);
        s.CommandBarHotkey ??= here.CommandBarHotkey;
        s.IgnoredAppUpdates = Union(here.IgnoredAppUpdates, backup.IgnoredAppUpdates);
        s.GameFolders = Union(here.GameFolders, backup.GameFolders);
        s.GamesIncluded = Union(here.GamesIncluded, backup.GamesIncluded);
        s.GamesExcluded = Union(here.GamesExcluded, backup.GamesExcluded);
        s.GameNames = Merge(here.GameNames, backup.GameNames);
        s.GamePictures = Merge(here.GamePictures, backup.GamePictures);
        return s;
    }

    private static List<GameReport> Combine(List<GameReport> here, List<GameReport> backup) =>
        here.Concat(backup).DistinctBy(r => r.Id).OrderByDescending(r => r.Start).Take(GameReportStore.Keep).ToList();

    private static string[] Union(string[]? here, string[]? backup) => (here ?? []).Concat(backup ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static Dictionary<string, string> Merge(Dictionary<string, string>? here, Dictionary<string, string>? backup)
    {
        var all = new Dictionary<string, string>(here ?? [], StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in backup ?? []) all[k] = v;
        return all;
    }

    // ---- loading happens at the next start, before anything has the files open

    private static string Pending(BackupPlaces p) => Path.Combine(p.DataFolder, "backup-to-load" + Extension);
    private static string PendingUndo(BackupPlaces p) => Path.Combine(p.DataFolder, "backup-to-undo" + Extension);
    /// <summary>How things were before the last loaded backup.</summary>
    public static string BeforeFile(BackupPlaces p) => Path.Combine(p.DataFolder, "before-backup" + Extension);

    public static bool CanUndo(BackupPlaces p) => File.Exists(BeforeFile(p));

    public static void LoadAtNextStart(string file, BackupPlaces p)
    {
        _ = Open(file);
        Directory.CreateDirectory(p.DataFolder);
        File.Copy(file, Pending(p), overwrite: true);
    }

    public static void UndoAtNextStart(BackupPlaces p) => File.Copy(BeforeFile(p), PendingUndo(p), overwrite: true);

    /// <summary>Does what was asked before the restart. Null when nothing was; otherwise what to tell the user.</summary>
    public static (bool Ok, string Text)? RunPending(BackupPlaces p, string? pcName, string? appVersion, DateTime now)
    {
        string load = Pending(p), undo = PendingUndo(p);
        bool undoing = File.Exists(undo);
        if (!undoing && !File.Exists(load)) return null;
        try
        {
            if (undoing)
            {
                Load(undo, p, exact: true);
                File.Delete(BeforeFile(p));
                return (true, "Everything is back to how it was before you loaded the backup.");
            }
            var info = Read(load);
            Save(BeforeFile(p), p, pcName, appVersion, now);   // without this there'd be no way back, so it comes first
            Load(load, p, exact: false);
            return (true, $"The backup from {info.Created:d MMMM yyyy} is loaded.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return (false, "The backup couldn't be loaded. " + e.Message);
        }
        finally
        {
            foreach (string f in new[] { load, undo })
                try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
