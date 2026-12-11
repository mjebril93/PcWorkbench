namespace PcWorkbench.Core.Crashes;

public enum ModuleRole
{
    /// <summary>A hardware driver the owner can update or roll back on the Drivers page.</summary>
    Driver,
    /// <summary>Part of Windows itself: rarely the real cause, it's where the damage was noticed.</summary>
    Windows,
    /// <summary>Security software (antivirus, anti-cheat): update or remove it.</summary>
    Security,
    /// <summary>An overlay or helper that injects itself into other programs (Discord, Steam, RivaTuner…).</summary>
    Overlay,
    /// <summary>Not recognised.</summary>
    Unknown,
}

/// <summary>A driver or program file named in a crash, described in plain words.</summary>
/// <param name="Friendly">"the NVIDIA graphics driver"</param>
/// <param name="DriverSearch">What to type on the Drivers page to find it ("NVIDIA"), when it's a hardware driver.</param>
public sealed record ModuleInfo(string File, string Friendly, ModuleRole Role, string? DriverSearch, bool IsGraphics = false);

/// <summary>Recognises common drivers and program files that show up in crashes.</summary>
public static class KnownModules
{
    private static readonly (string Prefix, string Friendly, ModuleRole Role, string? Search, bool Graphics)[] Prefixes =
    [
        // Graphics drivers (kernel and the parts loaded into games)
        ("nvlddmkm", "the NVIDIA graphics driver", ModuleRole.Driver, "NVIDIA", true),
        ("nvwgf2um", "the NVIDIA graphics driver", ModuleRole.Driver, "NVIDIA", true),
        ("nvd3dum", "the NVIDIA graphics driver", ModuleRole.Driver, "NVIDIA", true),
        ("nvoglv", "the NVIDIA graphics driver", ModuleRole.Driver, "NVIDIA", true),
        ("nvgpucomp", "the NVIDIA graphics driver", ModuleRole.Driver, "NVIDIA", true),
        ("nvwgf2", "the NVIDIA graphics driver", ModuleRole.Driver, "NVIDIA", true),
        ("nvhda", "the NVIDIA HDMI sound driver", ModuleRole.Driver, "NVIDIA", false),
        ("amdkmdag", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("atikmdag", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("atikmpag", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("amdxx", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("amdxc", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("atiumd", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("atio6axx", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("amdvlk", "the AMD graphics driver", ModuleRole.Driver, "AMD", true),
        ("igdkmd", "the Intel graphics driver", ModuleRole.Driver, "Intel", true),
        ("igd10iumd", "the Intel graphics driver", ModuleRole.Driver, "Intel", true),
        ("igd12umd", "the Intel graphics driver", ModuleRole.Driver, "Intel", true),
        ("igxelpicd", "the Intel graphics driver", ModuleRole.Driver, "Intel", true),
        ("igc64", "the Intel graphics driver", ModuleRole.Driver, "Intel", true),
        ("dxgkrnl", "Windows' graphics system", ModuleRole.Windows, null, true),
        ("dxgmms", "Windows' graphics system", ModuleRole.Windows, null, true),
        ("watchdog", "Windows' graphics watchdog", ModuleRole.Windows, null, true),

        // Network
        ("netwtw", "the Intel Wi-Fi driver", ModuleRole.Driver, "Wi-Fi", false),
        ("netwbw", "the Intel Wi-Fi driver", ModuleRole.Driver, "Wi-Fi", false),
        ("netwlv", "the Intel Wi-Fi driver", ModuleRole.Driver, "Wi-Fi", false),
        ("rtwlan", "the Realtek Wi-Fi driver", ModuleRole.Driver, "Realtek", false),
        ("rtux64w10", "the Realtek USB network driver", ModuleRole.Driver, "Realtek", false),
        ("rt640x64", "the Realtek network driver", ModuleRole.Driver, "Realtek", false),
        ("rt68cx21", "the Realtek network driver", ModuleRole.Driver, "Realtek", false),
        ("rtcx21", "the Realtek network driver", ModuleRole.Driver, "Realtek", false),
        ("e1d", "the Intel network driver", ModuleRole.Driver, "Intel", false),
        ("e1i", "the Intel network driver", ModuleRole.Driver, "Intel", false),
        ("e2f", "the Intel network driver", ModuleRole.Driver, "Intel", false),
        ("bcmwl", "the Broadcom Wi-Fi driver", ModuleRole.Driver, "Broadcom", false),
        ("athw", "the Qualcomm Atheros Wi-Fi driver", ModuleRole.Driver, "Qualcomm", false),
        ("qcwlan", "the Qualcomm Wi-Fi driver", ModuleRole.Driver, "Qualcomm", false),
        ("mtkwl", "the MediaTek Wi-Fi driver", ModuleRole.Driver, "MediaTek", false),
        ("killer", "the Killer network driver", ModuleRole.Driver, "Killer", false),
        ("tcpip", "Windows' network system", ModuleRole.Windows, null, false),
        ("ndis", "Windows' network system", ModuleRole.Windows, null, false),
        ("netio", "Windows' network system", ModuleRole.Windows, null, false),

        // Sound
        ("rtkvhd", "the Realtek sound driver", ModuleRole.Driver, "Realtek", false),
        ("rtkvhd64", "the Realtek sound driver", ModuleRole.Driver, "Realtek", false),
        ("intcaudiobus", "the Intel sound driver", ModuleRole.Driver, "Intel", false),

        // Storage and chipset
        ("iastor", "the Intel storage (RST) driver", ModuleRole.Driver, "Intel", false),
        ("amdsata", "the AMD storage driver", ModuleRole.Driver, "AMD", false),
        ("rcraid", "the AMD RAID driver", ModuleRole.Driver, "AMD", false),
        ("amdppm", "the AMD processor driver", ModuleRole.Driver, "AMD", false),
        ("amdpsp", "the AMD security processor driver", ModuleRole.Driver, "AMD", false),
        ("stornvme", "Windows' SSD (NVMe) driver", ModuleRole.Windows, null, false),
        ("storport", "Windows' storage system", ModuleRole.Windows, null, false),
        ("storahci", "Windows' SATA driver", ModuleRole.Windows, null, false),
        ("ntfs", "Windows' file system", ModuleRole.Windows, null, false),
        ("usbxhci", "Windows' USB driver", ModuleRole.Windows, null, false),
        ("ucx01000", "Windows' USB driver", ModuleRole.Windows, null, false),

        // Security and anti-cheat
        ("vgk", "Riot Vanguard (anti-cheat)", ModuleRole.Security, null, false),
        ("easyanticheat", "Easy Anti-Cheat", ModuleRole.Security, null, false),
        ("bedaisy", "BattlEye (anti-cheat)", ModuleRole.Security, null, false),
        ("faceit", "FACEIT anti-cheat", ModuleRole.Security, null, false),
        ("asw", "Avast or AVG antivirus", ModuleRole.Security, null, false),
        ("aswsp", "Avast or AVG antivirus", ModuleRole.Security, null, false),
        ("klif", "Kaspersky antivirus", ModuleRole.Security, null, false),
        ("bdselfpr", "Bitdefender antivirus", ModuleRole.Security, null, false),
        ("mfehidk", "McAfee antivirus", ModuleRole.Security, null, false),
        ("wdfilter", "Microsoft Defender", ModuleRole.Windows, null, false),

        // Overclocking and monitoring tools
        ("rtcore64", "MSI Afterburner (RTCore)", ModuleRole.Driver, null, false),
        ("amdryzenmasterdriver", "AMD Ryzen Master", ModuleRole.Driver, null, false),

        // Overlays that load into games
        ("gameoverlayrenderer", "the Steam overlay", ModuleRole.Overlay, null, false),
        ("discordhook", "the Discord overlay", ModuleRole.Overlay, null, false),
        ("rtsshooks", "RivaTuner (MSI Afterburner overlay)", ModuleRole.Overlay, null, false),
        ("nvspcap", "the NVIDIA overlay", ModuleRole.Overlay, null, false),
        ("obs-vulkan", "the OBS capture hook", ModuleRole.Overlay, null, false),
        ("graphics-hook", "the OBS capture hook", ModuleRole.Overlay, null, false),

        // Windows itself
        ("ntoskrnl", "Windows' core (ntoskrnl)", ModuleRole.Windows, null, false),
        ("ntkrnl", "Windows' core", ModuleRole.Windows, null, false),
        ("hal", "Windows' hardware layer", ModuleRole.Windows, null, false),
        ("win32k", "Windows' window system", ModuleRole.Windows, null, false),
        ("fltmgr", "Windows' file filter system", ModuleRole.Windows, null, false),
        ("ntdll", "Windows' own code (ntdll)", ModuleRole.Windows, null, false),
        ("kernelbase", "Windows' own code (KernelBase)", ModuleRole.Windows, null, false),
        ("kernel32", "Windows' own code", ModuleRole.Windows, null, false),
        ("ucrtbase", "Windows' C runtime", ModuleRole.Windows, null, false),
        ("msvcp", "the Visual C++ runtime", ModuleRole.Windows, null, false),
        ("vcruntime", "the Visual C++ runtime", ModuleRole.Windows, null, false),
        ("coreclr", "the .NET runtime", ModuleRole.Windows, null, false),
        ("clr.dll", "the .NET runtime", ModuleRole.Windows, null, false),
        ("combase", "Windows' own code", ModuleRole.Windows, null, false),
        ("d3d11", "DirectX", ModuleRole.Windows, null, true),
        ("d3d12", "DirectX", ModuleRole.Windows, null, true),
        ("dxgi", "DirectX", ModuleRole.Windows, null, true),
        ("memory_corruption", "damaged memory (possibly faulty RAM)", ModuleRole.Windows, null, false),
        ("hardware", "the hardware itself", ModuleRole.Windows, null, false),
    ];

    /// <summary>Plain description of a module file; unknown ones keep their file name.</summary>
    public static ModuleInfo Describe(string module)
    {
        string file = module.Trim();
        string name = file.ToLowerInvariant();
        // Longest matching prefix wins, so "rtkvhd64" beats "rtkvhd" and "aswsp" beats "asw".
        var match = Prefixes.Where(p => name.StartsWith(p.Prefix, StringComparison.Ordinal))
            .OrderByDescending(p => p.Prefix.Length).FirstOrDefault();
        if (match.Prefix is not null)
            return new ModuleInfo(file, match.Friendly, match.Role, match.Search, match.Graphics);
        bool isDriver = name.EndsWith(".sys", StringComparison.Ordinal);
        return new ModuleInfo(file, isDriver ? $"the driver {file}" : file, isDriver ? ModuleRole.Driver : ModuleRole.Unknown,
            isDriver ? Path.GetFileNameWithoutExtension(file) : null);
    }

    /// <summary>"NVIDIA GeForce RTX 4070" → the matching graphics driver; null when the vendor isn't recognised.</summary>
    public static ModuleInfo? GraphicsDriverFor(IEnumerable<string> gpuNames)
    {
        foreach (var gpu in gpuNames)
        {
            if (gpu.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return Describe("nvlddmkm.sys");
            if (gpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) || gpu.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return Describe("amdkmdag.sys");
        }
        // Intel last: laptops with a dedicated card usually crash in the dedicated one.
        return gpuNames.Any(g => g.Contains("Intel", StringComparison.OrdinalIgnoreCase)) ? Describe("igdkmd64.sys") : null;
    }

    /// <summary>Plain words for the common exception codes in app crashes.</summary>
    public static string? ExceptionMeaning(string? code) => code?.Trim().ToLowerInvariant().Replace("0x", "") switch
    {
        "c0000005" => "it used memory it didn't own",
        "c0000409" => "it stopped itself after detecting damaged data",
        "c0000374" => "its memory got damaged",
        "c00000fd" => "it ran out of stack space (endless loop)",
        "c0000006" => "it couldn't read part of itself from the disk",
        "c000001d" => "it tried an instruction this processor doesn't support",
        "c0000094" => "it divided by zero",
        "e0434352" => "a .NET error it didn't handle",
        "e06d7363" => "a C++ error it didn't handle",
        "80000003" => "it hit a debugging breakpoint",
        "c0000142" => "it couldn't start up properly",
        "c0000135" => "a file it needs is missing",
        "c0000417" => "a C runtime check failed",
        "40000015" => "it closed itself after a fatal error",
        _ => null,
    };
}
