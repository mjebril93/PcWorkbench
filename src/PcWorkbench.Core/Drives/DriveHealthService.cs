using PcWorkbench.Core.Common;

namespace PcWorkbench.Core.Drives;

public enum DriveHealthState { Healthy, Warning, Unhealthy, Unknown }

public sealed record DriveHealth(
    string DeviceId,
    string Model,
    string MediaType,
    string BusType,
    long SizeBytes,
    string? Firmware,
    DriveHealthState Health,
    string? OperationalStatus,
    // From the drive's reliability counters (SMART). Null when unavailable (needs admin, or not reported).
    int? TemperatureC,
    int? TemperatureMaxC,
    int? WearPercent,
    long? PowerOnHours,
    long? ReadErrors,
    long? WriteErrors,
    long? StartStopCycles)
{
    public int? LifeRemainingPercent => WearPercent is int w ? Math.Clamp(100 - w, 0, 100) : null;
    public bool HasReliabilityData => TemperatureC is not null || WearPercent is not null || PowerOnHours is not null;
}

public interface IDriveHealthService
{
    IReadOnlyList<DriveHealth> GetDrives();
}

/// <summary>Reads the Windows Storage WMI provider (what Get-PhysicalDisk / Get-StorageReliabilityCounter use).</summary>
public sealed class DriveHealthService : IDriveHealthService
{
    private const string Scope = @"root\Microsoft\Windows\Storage";

    public IReadOnlyList<DriveHealth> GetDrives()
    {
        var counters = Wmi.Query(Scope,
                "SELECT DeviceId, Temperature, TemperatureMax, Wear, PowerOnHours, ReadErrorsTotal, WriteErrorsTotal, StartStopCycleCount FROM MSFT_StorageReliabilityCounter",
                o => (Id: o.Str("DeviceId") ?? "", Row: o))
            .GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First().Row);

        // Counters are keyed by the same DeviceId as the physical disk on current Windows versions.
        return Wmi.Query(Scope,
            "SELECT DeviceId, FriendlyName, MediaType, BusType, HealthStatus, OperationalStatus, Size, FirmwareVersion FROM MSFT_PhysicalDisk",
            o =>
            {
                string id = o.Str("DeviceId") ?? "";
                counters.TryGetValue(id, out var c);
                return new DriveHealth(
                    id,
                    o.Str("FriendlyName") ?? "Unknown drive",
                    MediaTypeName(o.Get<ushort>("MediaType")),
                    BusTypeName(o.Get<ushort>("BusType")),
                    o.Get<long>("Size") ?? 0,
                    o.Str("FirmwareVersion"),
                    HealthState(o.Get<ushort>("HealthStatus")),
                    OperationalStatusText(o["OperationalStatus"] as ushort[]),
                    Positive(c?.Get<int>("Temperature")),
                    Positive(c?.Get<int>("TemperatureMax")),
                    c?.Get<int>("Wear"),
                    Positive(c?.Get<long>("PowerOnHours")),
                    c?.Get<long>("ReadErrorsTotal"),
                    c?.Get<long>("WriteErrorsTotal"),
                    c?.Get<long>("StartStopCycleCount"));
            }).OrderBy(d => d.DeviceId, StringComparer.Ordinal).ToList();
    }

    private static int? Positive(int? v) => v is > 0 ? v : null;
    private static long? Positive(long? v) => v is > 0 ? v : null;

    public static DriveHealthState HealthState(ushort? status) => status switch
    {
        0 => DriveHealthState.Healthy,
        1 => DriveHealthState.Warning,
        2 => DriveHealthState.Unhealthy,
        _ => DriveHealthState.Unknown,
    };

    public static string MediaTypeName(ushort? t) => t switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Drive" };

    public static string BusTypeName(ushort? t) => t switch
    {
        1 => "SCSI", 3 => "ATA", 6 => "Fibre Channel", 7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA",
        12 => "SD", 13 => "MMC", 15 => "File-backed", 16 => "Storage Spaces", 17 => "NVMe", _ => "Other",
    };

    private static string? OperationalStatusText(ushort[]? codes)
    {
        if (codes is null || codes.Length == 0) return null;
        return string.Join(", ", codes.Select(c => c switch
        {
            2 => "OK", 3 => "Degraded", 5 => "Predictive failure", 6 => "Error", 10 => "Stopped",
            11 => "In service", 13 => "Lost communication", 0xD00D => "Transient error", 0xD012 => "Not usable",
            _ => $"Status {c}",
        }));
    }
}
