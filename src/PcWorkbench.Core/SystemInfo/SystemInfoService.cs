using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace PcWorkbench.Core.SystemInfo;

public sealed class SystemInfoService : ISystemInfoService
{
    public SystemSnapshot GetSnapshot()
    {
        var (cores, threads, cpuName) = ReadCpu();
        var (total, available) = ReadMemory();
        return new SystemSnapshot(
            MachineName: Environment.MachineName,
            OsName: ReadOsName(),
            OsVersion: ReadOsVersion(),
            CpuName: cpuName,
            CpuCores: cores,
            CpuThreads: threads,
            Gpus: Query("SELECT Name FROM Win32_VideoController", o => o["Name"]?.ToString())
                .Where(n => !string.IsNullOrWhiteSpace(n) && !IsVirtualAdapter(n!)).Select(n => n!).ToList(),
            Motherboard: Query("SELECT Manufacturer, Product FROM Win32_BaseBoard",
                o => $"{o["Manufacturer"]} {o["Product"]}".Trim()).FirstOrDefault() ?? "Unknown",
            Bios: Query("SELECT Manufacturer, SMBIOSBIOSVersion FROM Win32_BIOS",
                o => $"{o["Manufacturer"]} {o["SMBIOSBIOSVersion"]}".Trim()).FirstOrDefault() ?? "Unknown",
            TotalMemoryBytes: total,
            AvailableMemoryBytes: available,
            Uptime: TimeSpan.FromMilliseconds(Environment.TickCount64),
            Drives: ReadDrives(),
            HasBattery: Query("SELECT Name FROM Win32_Battery", o => o["Name"]?.ToString()).Any());
    }

    public SystemSnapshot Refresh(SystemSnapshot previous)
    {
        var (total, available) = ReadMemory();
        return previous with
        {
            TotalMemoryBytes = total,
            AvailableMemoryBytes = available,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
            Drives = ReadDrives(),
        };
    }

    // Virtual display drivers (VR headsets, remote desktop, Windows' fallback driver) are not real GPUs.
    private static bool IsVirtualAdapter(string name) =>
        name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Remote Display", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Parsec", StringComparison.OrdinalIgnoreCase);

    private static string ReadOsName()
    {
        string? caption = Query("SELECT Caption FROM Win32_OperatingSystem", o => o["Caption"]?.ToString()).FirstOrDefault();
        return caption?.Replace("Microsoft ", "") ?? RuntimeInformation.OSDescription;
    }

    private static string ReadOsVersion()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string? display = key?.GetValue("DisplayVersion") as string;
        string? build = key?.GetValue("CurrentBuildNumber") as string;
        object? ubr = key?.GetValue("UBR");
        string version = build is null ? Environment.OSVersion.Version.ToString() : $"Build {build}{(ubr is null ? "" : "." + ubr)}";
        return display is null ? version : $"{display} ({version})";
    }

    private static (int Cores, int Threads, string Name) ReadCpu()
    {
        int cores = 0, threads = 0;
        string name = "Unknown CPU";
        foreach (var (c, t, n) in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor",
                     o => (Convert.ToInt32(o["NumberOfCores"]), Convert.ToInt32(o["NumberOfLogicalProcessors"]), o["Name"]?.ToString()?.Trim())))
        {
            cores += c;
            threads += t;
            if (!string.IsNullOrEmpty(n)) name = n;
        }
        return (cores, threads == 0 ? Environment.ProcessorCount : threads, name);
    }

    private static IReadOnlyList<DriveSnapshot> ReadDrives()
    {
        var list = new List<DriveSnapshot>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new DriveSnapshot(d.Name.TrimEnd('\\'), d.VolumeLabel, d.DriveFormat, d.TotalSize, d.TotalFreeSpace));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private static (long Total, long Available) ReadMemory()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? ((long)status.TotalPhys, (long)status.AvailPhys) : (0, 0);
    }

    private static List<T> Query<T>(string wql, Func<ManagementBaseObject, T> map, string scope = @"root\cimv2")
    {
        var results = new List<T>();
        try
        {
            using var searcher = new ManagementObjectSearcher(scope, wql);
            using var collection = searcher.Get();
            foreach (var obj in collection)
            {
                using (obj) results.Add(map(obj));
            }
        }
        catch (ManagementException) { }
        catch (COMException) { }
        return results;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
