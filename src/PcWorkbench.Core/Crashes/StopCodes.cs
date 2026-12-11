namespace PcWorkbench.Core.Crashes;

/// <summary>What kind of problem a stop code usually points to.</summary>
public enum StopCategory { Driver, Graphics, Memory, Disk, Hardware, Windows }

/// <summary>A blue screen stop code with its official name and what it means in plain words.</summary>
public sealed record StopCode(uint Code, string Name, string Meaning, StopCategory Category)
{
    public string Hex => StopCodes.Hex(Code);
}

/// <summary>Plain-words explanations of the most common blue screen stop codes.</summary>
public static class StopCodes
{
    private static readonly Dictionary<uint, StopCode> Table = new[]
    {
        new StopCode(0x0A, "IRQL_NOT_LESS_OR_EQUAL", "A driver used memory it wasn't allowed to.", StopCategory.Driver),
        new StopCode(0x18, "REFERENCE_BY_POINTER", "A driver mixed up its bookkeeping of shared Windows objects.", StopCategory.Driver),
        new StopCode(0x19, "BAD_POOL_HEADER", "Windows' shared memory was damaged, usually by a driver.", StopCategory.Driver),
        new StopCode(0x1A, "MEMORY_MANAGEMENT", "Windows found damaged memory. Often faulty RAM or an unstable overclock.", StopCategory.Memory),
        new StopCode(0x1E, "KMODE_EXCEPTION_NOT_HANDLED", "A driver hit an error it didn't handle.", StopCategory.Driver),
        new StopCode(0x24, "NTFS_FILE_SYSTEM", "The disk's file system ran into a problem.", StopCategory.Disk),
        new StopCode(0x3B, "SYSTEM_SERVICE_EXCEPTION", "A driver or Windows part crashed while doing work for a program.", StopCategory.Driver),
        new StopCode(0x3D, "INTERRUPT_EXCEPTION_NOT_HANDLED", "A driver crashed while handling a hardware signal.", StopCategory.Driver),
        new StopCode(0x4E, "PFN_LIST_CORRUPT", "Windows' list of memory pages was damaged. Often faulty RAM or a driver.", StopCategory.Memory),
        new StopCode(0x50, "PAGE_FAULT_IN_NONPAGED_AREA", "Something read memory that wasn't there. Usually a driver, sometimes faulty RAM.", StopCategory.Driver),
        new StopCode(0x7A, "KERNEL_DATA_INPAGE_ERROR", "Windows couldn't read data back from the disk.", StopCategory.Disk),
        new StopCode(0x7B, "INACCESSIBLE_BOOT_DEVICE", "Windows couldn't reach the drive it starts from.", StopCategory.Disk),
        new StopCode(0x7E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "A driver crashed and nothing caught the error.", StopCategory.Driver),
        new StopCode(0x7F, "UNEXPECTED_KERNEL_MODE_TRAP", "The processor hit an error it couldn't recover from. Often hardware or overclocking.", StopCategory.Hardware),
        new StopCode(0x9C, "MACHINE_CHECK_EXCEPTION", "The processor reported a hardware error.", StopCategory.Hardware),
        new StopCode(0x9F, "DRIVER_POWER_STATE_FAILURE", "A driver didn't respond while the PC was going to sleep or waking up.", StopCategory.Driver),
        new StopCode(0xC2, "BAD_POOL_CALLER", "A driver misused Windows' shared memory.", StopCategory.Driver),
        new StopCode(0xC4, "DRIVER_VERIFIER_DETECTED_VIOLATION", "Driver Verifier caught a driver breaking the rules.", StopCategory.Driver),
        new StopCode(0xC5, "DRIVER_CORRUPTED_EXPOOL", "A driver damaged Windows' shared memory.", StopCategory.Driver),
        new StopCode(0xD1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL", "A driver used memory it wasn't allowed to.", StopCategory.Driver),
        new StopCode(0xEF, "CRITICAL_PROCESS_DIED", "A part of Windows that must always run stopped.", StopCategory.Windows),
        new StopCode(0xF4, "CRITICAL_OBJECT_TERMINATION", "A part of Windows that must always run stopped, often because the disk stopped answering.", StopCategory.Disk),
        new StopCode(0xFC, "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "A driver tried to run code from memory that isn't allowed to hold code.", StopCategory.Driver),
        new StopCode(0x101, "CLOCK_WATCHDOG_TIMEOUT", "One processor core stopped answering. Often an unstable overclock or a processor problem.", StopCategory.Hardware),
        new StopCode(0x109, "CRITICAL_STRUCTURE_CORRUPTION", "Something changed protected parts of Windows. Often a faulty driver or RAM.", StopCategory.Memory),
        new StopCode(0x10E, "VIDEO_MEMORY_MANAGEMENT_INTERNAL", "The graphics driver lost track of graphics memory.", StopCategory.Graphics),
        new StopCode(0x116, "VIDEO_TDR_FAILURE", "The graphics card stopped responding and couldn't be restarted.", StopCategory.Graphics),
        new StopCode(0x117, "VIDEO_TDR_TIMEOUT_DETECTED", "The graphics card stopped responding for a moment.", StopCategory.Graphics),
        new StopCode(0x119, "VIDEO_SCHEDULER_INTERNAL_ERROR", "The graphics driver's task scheduling went wrong.", StopCategory.Graphics),
        new StopCode(0x124, "WHEA_UNCORRECTABLE_ERROR", "The hardware reported an error it couldn't fix: processor, RAM, power or overheating.", StopCategory.Hardware),
        new StopCode(0x133, "DPC_WATCHDOG_VIOLATION", "A driver took too long and froze the PC. Often storage (SSD) or network drivers.", StopCategory.Driver),
        new StopCode(0x139, "KERNEL_SECURITY_CHECK_FAILURE", "A driver damaged data Windows was protecting.", StopCategory.Driver),
        new StopCode(0x13A, "KERNEL_MODE_HEAP_CORRUPTION", "A driver damaged Windows' memory.", StopCategory.Driver),
        new StopCode(0x141, "VIDEO_ENGINE_TIMEOUT_DETECTED", "The graphics card stopped responding for a moment.", StopCategory.Graphics),
        new StopCode(0x154, "UNEXPECTED_STORE_EXCEPTION", "Windows' memory compression hit an error, often because the disk was slow or failing.", StopCategory.Disk),
        new StopCode(0x18B, "SECURE_KERNEL_ERROR", "Windows' protected core hit an error.", StopCategory.Windows),
        new StopCode(0x1A8, "BUGCODE_ID_DRIVER", "A driver crashed.", StopCategory.Driver),
    }.ToDictionary(s => s.Code);

    /// <summary>Codes like 0x1000007E are the same as 0x7E (the high bit only says parameters were saved).</summary>
    public static uint Normalize(uint code) => (code & 0x10000000) != 0 && code < 0x20000000 ? code & 0x0FFFFFFF : code;

    public static StopCode Lookup(uint code)
    {
        code = Normalize(code);
        return Table.TryGetValue(code, out var s) ? s
            : new StopCode(code, Hex(code), "Windows stopped to protect itself from an error.", StopCategory.Driver);
    }

    public static bool IsKnown(uint code) => Table.ContainsKey(Normalize(code));

    public static string Hex(uint code) => $"0x{code:X}";

    /// <summary>"0x00000116", "116", "0x116" → 0x116.</summary>
    public static uint? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string t = text.Trim();
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        return uint.TryParse(t, System.Globalization.NumberStyles.HexNumber, null, out uint v) ? v : null;
    }

    /// <summary>What to do about a blue screen when no driver could be named.</summary>
    public static string Advice(StopCategory category) => category switch
    {
        StopCategory.Graphics => "Update the graphics driver, or roll it back if this started after an update. If it keeps happening in games, check the graphics card's temperature and remove any overclock.",
        StopCategory.Memory => "Run Windows Memory Diagnostic (search for it in Start) and remove any RAM overclock (XMP/EXPO) to see if it stops.",
        StopCategory.Disk => "Check Drive health for a failing drive, and make sure drivers for storage (SSD, chipset) are up to date.",
        StopCategory.Hardware => "Remove any overclock, check temperatures on the Hardware monitor, and make sure the BIOS is up to date. If it keeps happening, the processor, RAM or power supply may be at fault.",
        StopCategory.Windows => "Run \"Check system files\" and \"Repair Windows\" (Repair tools on the Dashboard), and check Drive health.",
        _ => "Update or roll back recently changed drivers. If it keeps happening, \"Find the cause\" can name the driver.",
    };
}
