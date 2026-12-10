namespace PcWorkbench.Core.SystemInfo;

public sealed record DriveSnapshot(string Name, string Label, string FileSystem, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => TotalBytes - FreeBytes;
    public double UsedPercent => TotalBytes == 0 ? 0 : UsedBytes * 100.0 / TotalBytes;
}

public sealed record SystemSnapshot(
    string MachineName,
    string OsName,
    string OsVersion,
    string CpuName,
    int CpuCores,
    int CpuThreads,
    IReadOnlyList<string> Gpus,
    string Motherboard,
    string Bios,
    long TotalMemoryBytes,
    long AvailableMemoryBytes,
    TimeSpan Uptime,
    IReadOnlyList<DriveSnapshot> Drives,
    bool HasBattery)
{
    public long UsedMemoryBytes => TotalMemoryBytes - AvailableMemoryBytes;
    public double MemoryUsedPercent => TotalMemoryBytes == 0 ? 0 : UsedMemoryBytes * 100.0 / TotalMemoryBytes;
}
