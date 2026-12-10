namespace PcWorkbench.Core.RegistryCleaner;

public enum RegHive { User, Machine }

public enum IssueCategory { UninstallLeftovers, AppPaths, StartupEntries, SharedDlls, MuiCache, OpenWithApps }

/// <summary>One broken entry. <see cref="ValueName"/> null means the whole key is removed.</summary>
public sealed record RegistryIssue(
    IssueCategory Category,
    string Title,
    string Detail,
    RegHive Hive,
    string KeyPath,
    string? ValueName,
    string MissingPath)
{
    public string Id => $"{Hive}|{KeyPath}|{ValueName}";
    public bool NeedsAdmin => Hive == RegHive.Machine;
    public string FullPath => (Hive == RegHive.User ? @"HKEY_CURRENT_USER\" : @"HKEY_LOCAL_MACHINE\") + KeyPath;
}

public static class IssueCategories
{
    public static string Name(IssueCategory c) => c switch
    {
        IssueCategory.UninstallLeftovers => "Leftovers of uninstalled programs",
        IssueCategory.AppPaths => "Program paths (App Paths)",
        IssueCategory.StartupEntries => "Startup entries",
        IssueCategory.SharedDlls => "Shared DLL counters",
        IssueCategory.MuiCache => "Program name cache (MuiCache)",
        IssueCategory.OpenWithApps => "\"Open with\" programs",
        _ => c.ToString(),
    };

    public static string Explain(IssueCategory c) => c switch
    {
        IssueCategory.UninstallLeftovers => "Entries in Installed apps for programs whose files are already gone. Removing them only tidies the list.",
        IssueCategory.AppPaths => "Shortcuts Windows uses to start programs by name (e.g. from Run). These point to programs that no longer exist.",
        IssueCategory.StartupEntries => "Programs set to start at sign-in that no longer exist. Windows tries and fails to start them.",
        IssueCategory.SharedDlls => "Usage counters for shared library files that are already deleted.",
        IssueCategory.MuiCache => "Cached display names of programs that no longer exist. Harmless; Windows rebuilds it.",
        IssueCategory.OpenWithApps => "Programs offered in \"Open with\" that no longer exist.",
        _ => "",
    };
}
