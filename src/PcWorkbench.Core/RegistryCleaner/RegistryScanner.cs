using Microsoft.Win32;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.RegistryCleaner;

public interface IRegistryScanner
{
    IReadOnlyList<RegistryIssue> Scan(CancellationToken cancel = default);
}

/// <summary>Conservative checks only: each flags an entry that clearly points at something that no longer exists.</summary>
public sealed class RegistryScanner(RegistryLocations? locations = null, Func<string, bool>? isMissing = null) : IRegistryScanner
{
    private readonly RegistryLocations _loc = locations ?? RegistryLocations.Real;
    private readonly Func<string, bool> _missing = isMissing ?? (p => PathCheck.IsDefinitelyMissing(p));

    private const string Uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string Uninstall32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";
    private const string AppPaths32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths";
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string SharedDlls = @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string SharedDlls32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\SharedDLLs";
    private const string MuiCache = @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache";
    private const string Applications = @"Software\Classes\Applications";

    public IReadOnlyList<RegistryIssue> Scan(CancellationToken cancel = default)
    {
        var issues = new List<RegistryIssue>();
        void Add(IEnumerable<RegistryIssue> found) { cancel.ThrowIfCancellationRequested(); issues.AddRange(found); }

        Add(UninstallLeftovers(RegHive.Machine, Uninstall));
        Add(UninstallLeftovers(RegHive.Machine, Uninstall32));
        Add(UninstallLeftovers(RegHive.User, Uninstall));
        Add(AppPathIssues(RegHive.Machine, AppPaths));
        Add(AppPathIssues(RegHive.Machine, AppPaths32));
        Add(AppPathIssues(RegHive.User, AppPaths));
        Add(RunIssues(RegHive.User, Run));
        Add(RunIssues(RegHive.Machine, Run));
        Add(RunIssues(RegHive.Machine, Run32));
        Add(SharedDllIssues(SharedDlls));
        Add(SharedDllIssues(SharedDlls32));
        Add(MuiCacheIssues());
        Add(OpenWithIssues());
        return issues;
    }

    private IEnumerable<RegistryIssue> UninstallLeftovers(RegHive hive, string path)
    {
        using var root = _loc.Open(hive, path);
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var k = root!.OpenSubKey(name);
            if (k is null) continue;
            if (k.GetValue("DisplayName") is not string display || string.IsNullOrWhiteSpace(display)) continue;
            if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
            if (k.GetValue("WindowsInstaller") is int wi && wi == 1) continue;   // MSI: records live in several places, leave alone
            if (name.StartsWith('{') && Guid.TryParse(name, out _)) continue;   // product-code keys are usually MSI too

            string? uninstallExe = Program(k.GetValue("UninstallString") as string);
            if (uninstallExe is null || IsSystemTool(uninstallExe) || !_missing(uninstallExe)) continue;
            string? location = k.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(location) && !_missing(location)) continue;   // program folder still there

            yield return new RegistryIssue(IssueCategory.UninstallLeftovers, display.Trim(),
                $"Its uninstaller is gone: {uninstallExe}", hive, $@"{path}\{name}", null, uninstallExe);
        }
    }

    private IEnumerable<RegistryIssue> AppPathIssues(RegHive hive, string path)
    {
        using var root = _loc.Open(hive, path);
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var k = root!.OpenSubKey(name);
            string? target = (k?.GetValue(null) as string)?.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(target) || !_missing(target)) continue;
            yield return new RegistryIssue(IssueCategory.AppPaths, name, $"Points to {target}", hive, $@"{path}\{name}", null, target);
        }
    }

    private IEnumerable<RegistryIssue> RunIssues(RegHive hive, string path)
    {
        using var k = _loc.Open(hive, path);
        foreach (var name in k?.GetValueNames() ?? [])
        {
            if (k!.GetValue(name) is not string command) continue;
            if (CommandLine.ExtractExecutable(command) is not null) continue;   // resolves to a real file
            string? exe = Program(command);
            if (exe is null || !_missing(exe)) continue;
            yield return new RegistryIssue(IssueCategory.StartupEntries, name.Length > 0 ? name : "(unnamed)",
                $"Starts {exe}", hive, path, name, exe);
        }
    }

    private IEnumerable<RegistryIssue> SharedDllIssues(string path)
    {
        using var k = _loc.Open(RegHive.Machine, path);
        foreach (var name in k?.GetValueNames() ?? [])
        {
            if (!_missing(name)) continue;
            yield return new RegistryIssue(IssueCategory.SharedDlls, Path.GetFileName(name), name, RegHive.Machine, path, name, name);
        }
    }

    private IEnumerable<RegistryIssue> MuiCacheIssues()
    {
        using var k = _loc.Open(RegHive.User, MuiCache);
        foreach (var name in k?.GetValueNames() ?? [])
        {
            // Values look like "C:\path\app.exe.FriendlyAppName" or "...exe.ApplicationCompany".
            int exe = name.LastIndexOf(".exe.", StringComparison.OrdinalIgnoreCase);
            if (exe < 0) continue;
            string file = name[..(exe + 4)];
            if (!_missing(file)) continue;
            yield return new RegistryIssue(IssueCategory.MuiCache, Path.GetFileName(file), name, RegHive.User, MuiCache, name, file);
        }
    }

    private IEnumerable<RegistryIssue> OpenWithIssues()
    {
        using var root = _loc.Open(RegHive.User, Applications);
        foreach (var name in root?.GetSubKeyNames() ?? [])
        {
            using var cmd = root!.OpenSubKey($@"{name}\shell\open\command");
            string? exe = Program(cmd?.GetValue(null) as string);
            if (exe is null || !_missing(exe)) continue;
            yield return new RegistryIssue(IssueCategory.OpenWithApps, name, $"Opens files with {exe}", RegHive.User, $@"{Applications}\{name}", null, exe);
        }
    }

    /// <summary>The program part of a command line, kept even when the file no longer exists.</summary>
    private static string? Program(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        string c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (CommandLine.ExtractExecutable(c) is { } real) return real;
        if (c.StartsWith('"')) return c.IndexOf('"', 1) is > 1 and var end ? c[1..end] : null;
        // Unquoted: take up to the first ".exe" so "C:\Program Files\App\x.exe /S" works.
        int i = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return i > 0 ? c[..(i + 4)] : null;
    }

    private static bool IsSystemTool(string exe) =>
        Path.GetFileName(exe).ToLowerInvariant() is "msiexec.exe" or "rundll32.exe" or "cmd.exe" or "explorer.exe" or "powershell.exe";
}
