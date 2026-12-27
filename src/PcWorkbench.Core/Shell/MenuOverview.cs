using System.Diagnostics;

namespace PcWorkbench.Core.Shell;

public enum MenuSection { Leftovers, Apps, Windows }

/// <summary>Where you right-click.</summary>
public enum MenuPlace { Files, Folders, EmptySpace, Drives }

/// <summary>
/// A place a row appears in, with the registry entries behind it. Places that always go together ("Files and folders")
/// are one spot. An entry can be behind two spots, when an app registers for folders and drives at once and separately.
/// </summary>
public sealed record MenuSpot(string Label, IReadOnlyList<MenuPlace> Places, IReadOnlyList<ContextMenuEntry> Entries);

/// <summary>What you see as one line in the right-click menu.</summary>
/// <param name="Miss">What you'd miss without it, for the Windows entries people use every day.</param>
public sealed record MenuRow(string Name, string? Explanation, string? Miss, IReadOnlyList<MenuSpot> Spots)
{
    public IEnumerable<ContextMenuEntry> Entries => Spots.SelectMany(s => s.Entries).DistinctBy(e => e.Id);
    /// <summary>Add-ons are one switch for every place; commands can be switched per place.</summary>
    public bool PerPlace => Spots.Count > 1 && Entries.All(e => e.Kind == MenuEntryKind.Command);
    public bool ShiftOnly => Entries.All(e => e.ShiftOnly);

    /// <summary>
    /// The entries to switch so a spot goes on or off: everything behind it to hide it; to show it, only what belongs to
    /// that spot alone if there is such an entry, so other places stay as they are.
    /// </summary>
    public IReadOnlyList<ContextMenuEntry> ToSwitch(MenuSpot spot, bool on)
    {
        if (!on) return spot.Entries;
        var own = spot.Entries.Where(e => !Spots.Any(s => s != spot && s.Entries.Any(x => x.Id == e.Id))).ToList();
        return own.Count > 0 ? own : spot.Entries;
    }
}

public sealed record MenuApp(string Name, MenuSection Section, string? IconFile, IReadOnlyList<MenuRow> Rows);

/// <summary>Turns Explorer's raw entries into apps with rows named the way people see them.</summary>
public static class MenuOverview
{
    private sealed record Known(string App, string? Name, string? Explanation);

    /// <summary>Add-ons by file name. Their own names are for programmers; Name null keeps the entry's own name.</summary>
    private static readonly Dictionary<string, Known> ByFile = new(StringComparer.OrdinalIgnoreCase)
    {
        ["FileSyncShell64.dll"] = new("OneDrive", "OneDrive options", "Sharing, and choosing what stays on this PC, for files in OneDrive."),
        ["FencesMenu64.dll"] = new("Fences", "Fences options", "Fences' options for desktop icons."),
        ["nvshext.dll"] = new("NVIDIA Control Panel", "NVIDIA Control Panel", "Opens the graphics card's settings."),
        ["7-zip.dll"] = new("7-Zip", "7-Zip", "Pack and unpack archives."),
        ["RarExt.dll"] = new("WinRAR", "WinRAR", "Pack and unpack archives."),
        ["DropboxExt64.dll"] = new("Dropbox", "Dropbox options", "Sharing and syncing for files in Dropbox."),
        ["drivefsext.dll"] = new("Google Drive", "Google Drive options", "Sharing and syncing for files in Google Drive."),
        ["mbshlext.dll"] = new("Malwarebytes", "Scan with Malwarebytes", "Checks the file or folder for malware."),
        ["VSLauncher.exe"] = new("Visual Studio", null, "Opens the folder in Visual Studio."),
        ["Code.exe"] = new("Visual Studio Code", null, null),
    };

    private const string Bitlocker = "Encrypting drives. Only shows where BitLocker can be used.";

    /// <summary>Windows' own entries by internal name: a plain name, what it does, and what you'd miss.</summary>
    private static readonly Dictionary<string, (string Name, string? Explanation, string? Miss)> Windows = new(StringComparer.OrdinalIgnoreCase)
    {
        ["open"] = ("Open", "Opens the folder.", "Hiding it can stop folders from opening, even with a double-click."),
        ["Open With"] = ("Open with", "Choose which program opens a file.", "You couldn't pick another program for a file here."),
        ["SendTo"] = ("Send to", "Desktop shortcuts, zip folders, USB drives.", "You'd lose the quick way to make a desktop shortcut or copy to a USB drive."),
        ["New"] = ("New", "New folder, shortcut or document.", "You couldn't create a new folder with a right-click."),
        ["opennewtab"] = ("Open in new tab", null, null),
        ["opennewwindow"] = ("Open in new window", null, null),
        ["opennewprocess"] = ("Open in new process", "For troubleshooting Explorer.", null),
        ["pintohome"] = ("Pin to Quick access", "Keeps the folder in Explorer's side list.", null),
        ["pintohomefile"] = ("Add to Favorites", "Keeps the file on Explorer's Home page.", null),
        ["cmd"] = ("Open command window here", null, null),
        ["Powershell"] = ("Open PowerShell window here", null, null),
        ["CopyAsPathMenu"] = ("Copy as path", "Copies the full location as text.", null),
        ["Sharing"] = ("Give access to", "Shares a folder with others on your network.", null),
        ["ModernSharing"] = ("Share", "Sends a file with an app or to a nearby PC.", null),
        ["EncryptionMenu"] = ("Encrypt", "Windows' file encryption, mostly for work PCs.", null),
        ["Open With EncryptionMenu"] = ("Encrypt", "Windows' file encryption, mostly for work PCs.", null),
        ["UpdateEncryptionSettings"] = ("File ownership", "Personal or work file, only on PCs managed by a company.", null),
        ["UpdateEncryptionSettingsWork"] = ("File ownership", "Personal or work file, only on PCs managed by a company.", null),
        ["Library Location"] = ("Include in library", "Adds the folder to Documents, Music and so on.", null),
        ["PintoStartScreen"] = ("Pin to Start", null, null),
        ["{a2a9545d-a0c2-42b4-9708-a0b2badd77c8}"] = ("Pin to Start", null, null),
        ["{90AA3A4E-1CBA-4233-B8BB-535773D48449}"] = ("Pin to taskbar", null, null),
        ["{596AB062-B4D2-4215-9F74-E9109B0A8153}"] = ("Restore previous versions", "Goes back to an older copy, if Windows kept one.", null),
        ["{474C98EE-CF3D-41F5-80E3-4AAB0AB04301}"] = ("Always available offline", "Keeps network files on this PC, mostly for work PCs.", null),
        ["WorkFolders"] = ("Work Folders", "Syncs files with a company server.", null),
        ["EnhancedStorageShell"] = ("Password-protected USB drives", "Only for drives with that feature built in.", null),
        ["{D6791A63-E7E2-4fee-BF52-5DED8E86E9B8}"] = ("Phones and cameras", "Options for connected devices.", null),
        ["{fbeb8a05-beee-4442-804e-409d6c4515e9}"] = ("Burn to disc", "Only shows with a CD or DVD burner.", null),
        ["change-passphrase"] = ("BitLocker", Bitlocker, null), ["change-pin"] = ("BitLocker", Bitlocker, null), ["manage-bde"] = ("BitLocker", Bitlocker, null),
        ["resume-bde"] = ("BitLocker", Bitlocker, null), ["resume-bde-elev"] = ("BitLocker", Bitlocker, null), ["encrypt-bde"] = ("BitLocker", Bitlocker, null),
        ["encrypt-bde-elev"] = ("BitLocker", Bitlocker, null),
        ["unlock-bde"] = ("Unlock a BitLocker drive", "For opening a locked drive.", "You couldn't unlock an encrypted drive from here."),
    };

    /// <param name="product">A program's own name for itself, from the file; replaced in tests.</param>
    public static IReadOnlyList<MenuApp> Build(IEnumerable<ContextMenuEntry> entries, Func<string, string?>? product = null)
    {
        product ??= ProductName;
        var named = entries.Where(e => !e.NeverShown).Select(e => (Entry: e, As: Identify(e, product))).ToList();
        return named
            .GroupBy(x => (x.As.Section, App: x.As.App.ToUpperInvariant()))
            .Select(g => new MenuApp(g.First().As.App, g.Key.Section, g.Select(x => x.Entry.FilePath).FirstOrDefault(IsProgram) ?? g.Select(x => x.Entry.FilePath).FirstOrDefault(f => f is not null),
                g.GroupBy(x => (Name: x.As.Name.ToUpperInvariant(), x.Entry.Kind)).Select(r => Row(r.First().As, r.Select(x => x.Entry).ToList()))
                    .OrderBy(r => r.Miss is null).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList()))
            .OrderBy(a => a.Section).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static bool IsProgram(string? f) => f?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true;

    private static MenuRow Row(Identity id, List<ContextMenuEntry> entries)
    {
        var spots = Enum.GetValues<MenuPlace>()
            .Select(p => (Place: p, Behind: entries.Where(e => e.Locations.Any(l => PlacesOf(l).Contains(p))).ToList()))
            .Where(x => x.Behind.Count > 0)
            .GroupBy(x => string.Join("|", x.Behind.Select(e => e.Id)))
            .Select(g => new MenuSpot(Label(g.Select(x => x.Place).ToList()), g.Select(x => x.Place).ToList(), g.First().Behind)).ToList();
        return new MenuRow(id.Name, id.Explanation, id.Miss, spots);
    }

    /// <summary>"Files", "Files and folders", "Files, folders and drives".</summary>
    private static string Label(List<MenuPlace> places)
    {
        var names = places.Select((p, i) => p switch { MenuPlace.EmptySpace => "empty space", _ => p.ToString().ToLowerInvariant() }).ToList();
        string all = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        return char.ToUpperInvariant(all[0]) + all[1..];
    }

    private static MenuPlace[] PlacesOf(string location) => location switch
    {
        "Files" => [MenuPlace.Files],
        "Files and folders" => [MenuPlace.Files, MenuPlace.Folders],
        "Folders and drives" => [MenuPlace.Folders, MenuPlace.Drives],
        "Folder background" => [MenuPlace.EmptySpace],
        "Drives" => [MenuPlace.Drives],
        _ => [MenuPlace.Folders],
    };

    private sealed record Identity(string App, MenuSection Section, string Name, string? Explanation, string? Miss);

    private static Identity Identify(ContextMenuEntry e, Func<string, string?> product)
    {
        // A maker's add-on can sit in Windows' folders too (graphics drivers do).
        bool windows = e.IsWindows && (e.Publisher is null || e.Publisher.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase));
        if (windows)
            return Windows.TryGetValue(e.Verb, out var w) || (e.Clsid is not null && Windows.TryGetValue(e.Clsid, out w))
                ? new("Windows", MenuSection.Windows, w.Name, w.Explanation, w.Miss) : new("Windows", MenuSection.Windows, e.Name, null, null);

        var section = e.FileMissing ? MenuSection.Leftovers : MenuSection.Apps;
        string file = Path.GetFileName(e.FilePath ?? "");
        Known? known = ByFile.GetValueOrDefault(file);
        if (e.Verb.Equals("EPP", StringComparison.OrdinalIgnoreCase)) known = new("Microsoft Defender", "Scan with Microsoft Defender", "Checks the file or folder for viruses.");
        else if (e.Name.Equals("ArmouryCrate", StringComparison.OrdinalIgnoreCase)) known = new("Armoury Crate", "Armoury Crate", "Shortcuts to games and Asus settings.");
        string app = known?.App ?? AppName(e, product);
        string name = known?.Name ?? Tidy(e.Name, app);
        return new(app, section, name, known?.Explanation ?? (known is null && e.Kind == MenuEntryKind.ShellExtension ? "Adds this app's own options." : null), null);
    }

    /// <summary>"TeraCopy.Folder" and "TeraCopy" are the app's own menu; anything written for people stays as it is.</summary>
    private static string Tidy(string name, string app) =>
        !name.Contains(' ') && name.StartsWith(app.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) ? app : name;

    private static string AppName(ContextMenuEntry e, Func<string, string?> product)
    {
        if (e.FilePath is not { } file) return e.Name;
        if (!e.FileMissing && product(file) is { } p && Clean(p) is { Length: > 1 } name) return name;
        // The folder it's installed in: C:\Program Files\TeraCopy\Context.dll is TeraCopy.
        string[] parts = file.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        int i = Array.FindIndex(parts, x => x.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase) || x.Equals("Programs", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 2 < parts.Length ? parts[i + 1] : e.Publisher ?? Path.GetFileNameWithoutExtension(file);
    }

    private static string Clean(string product)
    {
        string p = product.Replace("®", "").Replace("™", "").Replace("(R)", "").Trim();
        return p.Contains("Operating System", StringComparison.OrdinalIgnoreCase) ? "" : p;
    }

    private static string? ProductName(string file)
    {
        try { return File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).ProductName : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
