namespace PcWorkbench.Core.Startup;

public enum StartupSource
{
    RegistryUser,       // HKCU\...\Run
    RegistryMachine,    // HKLM\...\Run
    RegistryMachine32,  // HKLM\SOFTWARE\WOW6432Node\...\Run (32-bit apps)
    FolderUser,         // %APPDATA%\...\Startup
    FolderCommon,       // %PROGRAMDATA%\...\StartUp
    ScheduledTask,      // logon-triggered task outside \Microsoft\
}

/// <param name="Key">Registry value name, startup file name, or full task path: what <see cref="IStartupManager.SetEnabled"/> acts on.</param>
/// <param name="Command">The full command line that runs at sign-in.</param>
/// <param name="ExecutablePath">The resolved program file, if it could be found.</param>
public sealed record StartupEntry(
    string Name,
    string Key,
    StartupSource Source,
    string Command,
    string? ExecutablePath,
    string? Publisher,
    bool IsEnabled)
{
    public bool RequiresAdmin => Source is StartupSource.RegistryMachine or StartupSource.RegistryMachine32
        or StartupSource.FolderCommon or StartupSource.ScheduledTask;

    public string SourceLabel => Source switch
    {
        StartupSource.RegistryUser => "Registry (you)",
        StartupSource.RegistryMachine => "Registry (all users)",
        StartupSource.RegistryMachine32 => "Registry (all users, 32-bit)",
        StartupSource.FolderUser => "Startup folder (you)",
        StartupSource.FolderCommon => "Startup folder (all users)",
        StartupSource.ScheduledTask => "Scheduled task",
        _ => Source.ToString(),
    };

    public string Id => $"{Source}:{Key}";
}
