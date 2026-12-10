using Microsoft.Win32;

namespace PcWorkbench.Core.Shell;

/// <summary>
/// PcWorkbench's own entries in Explorer's right-click menu, per user (HKCU\Software\Classes, no admin needed).
/// On Windows 11 classic verbs appear under "Show more options".
/// </summary>
public sealed class ExplorerMenu(string classesRoot = @"Software\Classes")
{
    private static readonly (string Class, string Verb, string Text, string Arg)[] Entries =
    [
        ("*", "PcWorkbench.Unlock", "Unlock with PcWorkbench", "--unlock"),
        ("Directory", "PcWorkbench.Unlock", "Unlock with PcWorkbench", "--unlock"),
        ("Directory", "PcWorkbench.DiskUsage", "Analyze disk usage with PcWorkbench", "--disk"),
        ("Drive", "PcWorkbench.DiskUsage", "Analyze disk usage with PcWorkbench", "--disk"),
    ];

    public bool IsInstalled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\*\shell\PcWorkbench.Unlock\command");
            return k is not null;
        }
    }

    public string? InstalledExe
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\*\shell\PcWorkbench.Unlock\command");
            return k?.GetValue(null) is string cmd && cmd.StartsWith('"') ? cmd[1..cmd.IndexOf('"', 1)] : null;
        }
    }

    public void Install(string exePath)
    {
        foreach (var (cls, verb, text, arg) in Entries)
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"{classesRoot}\{cls}\shell\{verb}");
            key.SetValue(null, text);
            key.SetValue("MUIVerb", text);
            key.SetValue("Icon", $"\"{exePath}\",0");
            using var cmd = key.CreateSubKey("command");
            cmd.SetValue(null, $"\"{exePath}\" {arg} \"%1\"");
        }
        NotifyShell();
    }

    public void Remove()
    {
        foreach (var (cls, verb, _, _) in Entries)
            Registry.CurrentUser.DeleteSubKeyTree($@"{classesRoot}\{cls}\shell\{verb}", throwOnMissingSubKey: false);
        NotifyShell();
    }

    private static void NotifyShell() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
