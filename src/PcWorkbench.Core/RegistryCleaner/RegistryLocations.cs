using Microsoft.Win32;

namespace PcWorkbench.Core.RegistryCleaner;

/// <summary>Where the "current user" and "machine" registries are. Tests point both at a scratch key in HKCU.</summary>
public sealed class RegistryLocations
{
    public static readonly RegistryLocations Real = new(Registry.CurrentUser, "", Registry.LocalMachine, "");

    public RegistryLocations(RegistryKey userHive, string userPrefix, RegistryKey machineHive, string machinePrefix)
    {
        UserHive = userHive;
        UserPrefix = userPrefix;
        MachineHive = machineHive;
        MachinePrefix = machinePrefix;
    }

    public RegistryKey UserHive { get; }
    public string UserPrefix { get; }
    public RegistryKey MachineHive { get; }
    public string MachinePrefix { get; }

    public RegistryKey HiveOf(RegHive hive) => hive == RegHive.User ? UserHive : MachineHive;
    public string Full(RegHive hive, string path) => (hive == RegHive.User ? UserPrefix : MachinePrefix) + path;

    public RegistryKey? Open(RegHive hive, string path, bool writable = false) => HiveOf(hive).OpenSubKey(Full(hive, path), writable);
}
