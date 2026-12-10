namespace PcWorkbench.Core.Apps;

public enum AppScope { User, Machine, Machine32 }

public sealed record InstalledApp(
    string Name,
    string? Publisher,
    string? Version,
    DateTime? InstallDate,
    long? SizeBytes,
    string? UninstallCommand,
    string? InstallLocation,
    string? IconPath,
    AppScope Scope,
    string RegistryKey)
{
    public bool CanUninstall => !string.IsNullOrWhiteSpace(UninstallCommand);
}
