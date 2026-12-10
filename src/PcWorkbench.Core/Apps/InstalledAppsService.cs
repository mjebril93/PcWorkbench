using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.Apps;

public interface IInstalledAppsService
{
    IReadOnlyList<InstalledApp> GetApps();

    /// <summary>Starts the app's own uninstaller (it shows its own UI / UAC prompt). Returns the process, if any.</summary>
    Process? StartUninstall(InstalledApp app);
}

public sealed class InstalledAppsService : IInstalledAppsService
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32Path = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public IReadOnlyList<InstalledApp> GetApps()
    {
        var apps = new List<InstalledApp>();
        Read(apps, RegistryHive.LocalMachine, UninstallPath, AppScope.Machine);
        Read(apps, RegistryHive.LocalMachine, Uninstall32Path, AppScope.Machine32);
        Read(apps, RegistryHive.CurrentUser, UninstallPath, AppScope.User);

        // The same product often registers twice (e.g. 32- and 64-bit keys): keep one per name+version.
        return apps
            .GroupBy(a => (a.Name.ToUpperInvariant(), a.Version))
            .Select(g => g.OrderByDescending(a => a.CanUninstall).ThenByDescending(a => a.SizeBytes ?? 0).First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public Process? StartUninstall(InstalledApp app)
    {
        if (!app.CanUninstall) throw new InvalidOperationException($"{app.Name} has no uninstaller registered.");
        Sentinel.OwnChanges.Record(Sentinel.WatchKind.App, app.RegistryKey);
        var (file, args) = SplitCommand(app.UninstallCommand!);
        // UseShellExecute lets Windows show the UAC prompt if the uninstaller needs admin.
        return Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
    }

    /// <summary>Splits an uninstall command into program and arguments ("MsiExec.exe /X{GUID}", quoted paths, ...).</summary>
    public static (string File, string Args) SplitCommand(string command, Func<string, bool>? fileExists = null,
        IReadOnlyList<string>? searchDirs = null)
    {
        string cmd = Environment.ExpandEnvironmentVariables(command.Trim());
        if (cmd.StartsWith('"'))
        {
            int q = cmd.IndexOf('"', 1);
            return q > 0 ? (cmd[1..q], cmd[(q + 1)..].Trim()) : (cmd.Trim('"'), "");
        }
        // Unquoted: the program is the shortest space-separated prefix that resolves to a real file
        // ("C:\Program Files\App\uninstall.exe /S" -> program + "/S").
        for (int i = 0; i <= cmd.Length; i++)
        {
            if (i < cmd.Length && cmd[i] != ' ') continue;
            string candidate = cmd[..i];
            // Shorter prefixes were already tried and didn't resolve, so the first hit is exactly the program.
            if (CommandLine.ExtractExecutable(candidate, fileExists, searchDirs) is { } exe)
                return (exe, i < cmd.Length ? cmd[(i + 1)..].Trim() : "");
        }
        int sp = cmd.IndexOf(' ');
        return sp < 0 ? (cmd, "") : (cmd[..sp], cmd[(sp + 1)..].Trim());
    }

    private static void Read(List<InstalledApp> apps, RegistryHive hive, string path, AppScope scope)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var root = baseKey.OpenSubKey(path);
        if (root is null) return;
        foreach (string subName in root.GetSubKeyNames())
        {
            using var key = root.OpenSubKey(subName);
            if (key is null) continue;
            string? name = (key.GetValue("DisplayName") as string)?.Trim();
            if (string.IsNullOrEmpty(name)) continue;
            // Hidden components, updates and patches aren't apps you'd uninstall yourself (Settings hides them too).
            if (key.GetValue("SystemComponent") is int sc && sc == 1) continue;
            if (key.GetValue("ParentKeyName") is not null) continue;
            if (key.GetValue("ReleaseType") is string rt && (rt.Contains("Update") || rt.Contains("Hotfix"))) continue;

            string? uninstall = key.GetValue("UninstallString") as string;
            if (key.GetValue("NoRemove") is int nr && nr == 1) uninstall = null;

            long? size = key.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
            apps.Add(new InstalledApp(
                name,
                (key.GetValue("Publisher") as string)?.Trim(),
                (key.GetValue("DisplayVersion") as string)?.Trim(),
                ParseDate(key.GetValue("InstallDate") as string),
                size,
                uninstall,
                (key.GetValue("InstallLocation") as string)?.Trim().Trim('"'),
                IconFile(key.GetValue("DisplayIcon") as string),
                scope,
                $@"{(hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")}\{path}\{subName}"));
        }
    }

    public static DateTime? ParseDate(string? yyyymmdd) =>
        DateTime.TryParseExact(yyyymmdd?.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>DisplayIcon is "path" or "path,index" (sometimes quoted).</summary>
    public static string? IconFile(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon)) return null;
        string s = displayIcon.Trim();
        int comma = s.LastIndexOf(',');
        if (comma > 0 && int.TryParse(s[(comma + 1)..].Trim(), out _)) s = s[..comma];
        s = Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
        return File.Exists(s) ? s : null;
    }
}
