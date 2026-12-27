using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.Shell;

public enum MenuEntryKind { Command, ShellExtension }

public sealed record ContextMenuEntry(
    string Id,
    MenuEntryKind Kind,
    string Name,
    IReadOnlyList<string> Locations,
    string? FilePath,
    string? Publisher,
    bool IsWindows,
    bool Enabled,
    bool IsMachineWide,
    string? Clsid,
    IReadOnlyList<string> RegistryPaths)
{
    /// <summary>The entry's internal name, the same in every language: "opennewtab", "EPP".</summary>
    public string Verb => RegistryPaths.Count == 0 ? "" : RegistryPaths[0][(RegistryPaths[0].LastIndexOf('\\') + 1)..].Trim();
    /// <summary>Only for programs to call; Explorer never shows it.</summary>
    public bool NeverShown { get; init; }
    /// <summary>Only appears when Shift is held while right-clicking.</summary>
    public bool ShiftOnly { get; init; }
    /// <summary>The program or DLL it points to is gone: usually left over from an uninstalled app.</summary>
    public bool FileMissing => FilePath is not null && Path.IsPathRooted(FilePath) && !File.Exists(FilePath);
}

/// <summary>
/// Lists Explorer right-click entries and switches them off/on the reversible, standard ways:
/// a "LegacyDisable" value on command verbs, and the "Shell Extensions\Blocked" list for extension DLLs.
/// </summary>
public sealed class ContextMenuManager
{
    public static readonly (string Class, string Label)[] Places =
    [
        ("*", "Files"),
        ("AllFilesystemObjects", "Files and folders"),
        ("Directory", "Folders"),
        ("Folder", "Folders and drives"),
        ("Directory\\Background", "Folder background"),
        ("Drive", "Drives"),
    ];

    private readonly string _userClasses;
    private readonly string _machineClasses;
    private readonly string _blocked;

    public ContextMenuManager(string userClasses = @"Software\Classes", string machineClasses = @"Software\Classes",
        string blocked = @"Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked")
    {
        _userClasses = userClasses;
        _machineClasses = machineClasses;
        _blocked = blocked;
    }

    public IReadOnlyList<ContextMenuEntry> GetEntries()
    {
        var blocked = BlockedClsids();
        var commands = new Dictionary<string, ContextMenuEntry>(StringComparer.OrdinalIgnoreCase);
        var extensions = new Dictionary<string, (string Name, List<string> Places, List<string> Paths, bool Machine)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, root, machine) in Hives())
        {
            foreach (var (cls, label) in Places)
            {
                // Command verbs: <class>\shell\<verb>
                using (var shell = hive.OpenSubKey($@"{root}\{cls}\shell"))
                {
                    foreach (var verb in shell?.GetSubKeyNames() ?? [])
                    {
                        using var vk = shell!.OpenSubKey(verb);
                        if (vk is null) continue;
                        string path = $@"{(machine ? "HKLM" : "HKCU")}\{root}\{cls}\shell\{verb}";
                        string id = "cmd:" + path;
                        string? file = CommandFile(vk);
                        string name = DisplayName(vk, verb);
                        bool windows = IsWindowsFile(file) || (file is null && IsBuiltInVerb(verb));
                        commands[id] = new ContextMenuEntry(id, MenuEntryKind.Command, name, [label], file, Publisher(file),
                            windows, vk.GetValue("LegacyDisable") is null, machine, null, [path])
                        {
                            // Windows ships "find" switched off; its search box replaced it.
                            NeverShown = vk.GetValue("ProgrammaticAccessOnly") is not null || (windows && verb.Equals("find", StringComparison.OrdinalIgnoreCase)),
                            ShiftOnly = vk.GetValue("Extended") is not null,
                        };
                    }
                }

                // Shell extensions: <class>\shellex\ContextMenuHandlers\<name> = {CLSID}
                using var handlers = hive.OpenSubKey($@"{root}\{cls}\shellex\ContextMenuHandlers");
                foreach (var handler in handlers?.GetSubKeyNames() ?? [])
                {
                    using var hk = handlers!.OpenSubKey(handler);
                    string? clsid = AsClsid(hk?.GetValue(null) as string) ?? AsClsid(handler);
                    if (clsid is null) continue;
                    string path = $@"{(machine ? "HKLM" : "HKCU")}\{root}\{cls}\shellex\ContextMenuHandlers\{handler}";
                    if (!extensions.TryGetValue(clsid, out var e))
                        extensions[clsid] = e = (AsClsid(handler) is null ? handler.Trim() : "", [], [], machine);
                    if (!e.Places.Contains(label)) e.Places.Add(label);
                    e.Paths.Add(path);
                }
            }
        }

        var list = commands.Values.ToList();
        foreach (var (clsid, e) in extensions)
        {
            string? dll = ClsidDll(clsid);
            // Prefer the extension's registered name ("Microsoft Defender…") over the handler key ("EPP"),
            // unless it's a generic "XYZ Class" placeholder.
            string? registered = ClsidName(clsid);
            bool useful = registered is not null && !registered.EndsWith(" Class", StringComparison.OrdinalIgnoreCase)
                          && AsClsid(registered) is null && registered.Length > 3;
            string name = useful ? registered! : !string.IsNullOrWhiteSpace(e.Name) ? e.Name : registered ?? clsid;
            list.Add(new ContextMenuEntry("ext:" + clsid, MenuEntryKind.ShellExtension, name, e.Places, dll, Publisher(dll),
                IsWindowsFile(dll) || dll is null, !blocked.Contains(clsid), true, clsid, e.Paths));
        }
        return list.OrderBy(x => x.IsWindows).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Command verbs in HKLM and all shell extensions need admin (the Blocked list lives in HKLM).</summary>
    public static bool NeedsAdmin(ContextMenuEntry e) => e.Kind == MenuEntryKind.ShellExtension || e.IsMachineWide;

    public void SetEnabled(ContextMenuEntry entry, bool enabled)
    {
        Sentinel.OwnChanges.Record(Sentinel.WatchKind.ContextMenu, entry.Id);
        if (entry.Kind == MenuEntryKind.Command)
        {
            foreach (var p in entry.RegistryPaths)
            {
                var (hive, sub) = Split(p);
                using var key = hive.OpenSubKey(sub, writable: true) ?? throw new InvalidOperationException("That menu entry no longer exists.");
                if (enabled) key.DeleteValue("LegacyDisable", throwOnMissingValue: false);
                else key.SetValue("LegacyDisable", "");
            }
        }
        else
        {
            using var key = MachineHive().CreateSubKey(_blocked, writable: true);
            if (enabled) key.DeleteValue(entry.Clsid!, throwOnMissingValue: false);
            else key.SetValue(entry.Clsid!, $"Disabled by PcWorkbench: {entry.Name}");
            // An HKCU block would also hide it; clear ours if present when re-enabling.
            if (enabled)
            {
                using var user = Registry.CurrentUser.OpenSubKey(_blocked, writable: true);
                user?.DeleteValue(entry.Clsid!, throwOnMissingValue: false);
            }
        }
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    // Tests point both "hives" at HKCU sub-keys; real use reads HKCU and HKLM.
    private bool TestMode => _machineClasses != @"Software\Classes" && _machineClasses.StartsWith(@"Software\PcWorkbenchTests", StringComparison.OrdinalIgnoreCase);
    private RegistryKey MachineHive() => TestMode ? Registry.CurrentUser : Registry.LocalMachine;

    private IEnumerable<(RegistryKey Hive, string Root, bool Machine)> Hives()
    {
        yield return (Registry.CurrentUser, _userClasses, false);
        yield return (MachineHive(), _machineClasses, true);
    }

    private (RegistryKey, string) Split(string path) =>
        path.StartsWith(@"HKLM\") ? (MachineHive(), path[5..]) : (Registry.CurrentUser, path[5..]);

    private HashSet<string> BlockedClsids()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { MachineHive(), Registry.CurrentUser }.Distinct())
        {
            using var k = hive.OpenSubKey(_blocked);
            foreach (var v in k?.GetValueNames() ?? []) set.Add(v);
        }
        return set;
    }

    private static string? AsClsid(string? s) =>
        s is not null && Guid.TryParse(s.Trim(), out var g) ? g.ToString("B").ToUpperInvariant() : null;

    private static string? CommandFile(RegistryKey verb)
    {
        using var cmd = verb.OpenSubKey("command");
        if (cmd?.GetValue(null) is string line && !string.IsNullOrWhiteSpace(line))
        {
            line = Environment.ExpandEnvironmentVariables(line).Trim();
            return CommandLine.ExtractExecutable(line)
                   ?? (line.StartsWith('"') && line.IndexOf('"', 1) is > 1 and var end ? line[1..end] : null); // keep missing paths
        }
        foreach (var name in new[] { "ExplorerCommandHandler" })
            if (AsClsid(verb.GetValue(name) as string) is { } clsid) return ClsidDll(clsid);
        if (AsClsid(cmd?.GetValue("DelegateExecute") as string) is { } de) return ClsidDll(de);
        return null;
    }

    private static string DisplayName(RegistryKey verb, string fallback)
    {
        foreach (var raw in new[] { verb.GetValue("MUIVerb") as string, verb.GetValue(null) as string })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string text = raw.StartsWith('@') ? LoadIndirect(raw) ?? "" : raw;
            text = text.Replace("&", "").Trim();
            if (text.Length > 0) return text;
        }
        return fallback;
    }

    private static string? ClsidDll(string clsid)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var b = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
            using var k = b.OpenSubKey($@"CLSID\{clsid}\InprocServer32");
            if (k?.GetValue(null) is string dll && dll.Length > 0)
                return Environment.ExpandEnvironmentVariables(dll.Trim('"'));
        }
        return null;
    }

    private static string? ClsidName(string clsid)
    {
        using var k = Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid}");
        return k?.GetValue(null) is string s && s.Length > 0 ? s : null;
    }

    private static string? Publisher(string? file)
    {
        if (file is null || !File.Exists(file)) return null;
        try { return FileVersionInfo.GetVersionInfo(file).CompanyName?.Trim() is { Length: > 0 } c ? c : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    private static bool IsWindowsFile(string? file) =>
        file is not null && (file.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)
                             || !Path.IsPathRooted(file) && !file.Contains('\\'));

    private static readonly HashSet<string> BuiltInVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "open", "explore", "find", "opennewwindow", "opennewtab", "opennewprocess", "pintohome", "pintohomefile",
        "removeproperties", "cmd", "Powershell", "runas", "print", "edit",
    };

    private static bool IsBuiltInVerb(string verb) =>
        BuiltInVerbs.Contains(verb) || verb.Contains("-bde", StringComparison.OrdinalIgnoreCase)
        || verb.StartsWith("UpdateEncryption", StringComparison.OrdinalIgnoreCase) || verb.StartsWith("change-p", StringComparison.OrdinalIgnoreCase);

    private static string? LoadIndirect(string source)
    {
        var sb = new StringBuilder(512);
        return SHLoadIndirectString(source, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
