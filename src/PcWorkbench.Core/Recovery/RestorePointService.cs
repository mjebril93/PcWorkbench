using System.Management;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.Core.Recovery;

public sealed record RestorePoint(int Sequence, string Description, DateTime Created);

public enum RestorePointStatus { Created, RecentExists, NotAdmin, ProtectionOff, Failed }

public sealed record RestorePointResult(RestorePointStatus Status, string Message, RestorePoint? Point = null)
{
    /// <summary>True when a restore point from right now (or the last 24 h) protects the change.</summary>
    public bool IsCovered => Status is RestorePointStatus.Created or RestorePointStatus.RecentExists;
}

public interface IRestorePointService
{
    RestorePoint? GetLatest();
    RestorePointResult Create(string description);
}

/// <summary>
/// System Restore through WMI (root\default:SystemRestore). Needs admin. Windows silently skips a new point if one was
/// made in the last 24 hours, while still reporting success, so the newest point is compared before and after.
/// </summary>
public sealed class RestorePointService : IRestorePointService
{
    private const int ModifySettings = 12;
    private const int BeginSystemChange = 100;

    public RestorePoint? GetLatest()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT SequenceNumber, Description, CreationTime FROM SystemRestore");
            using var results = searcher.Get();
            return results.Cast<ManagementObject>()
                .Select(m => new RestorePoint(
                    Convert.ToInt32(m["SequenceNumber"]),
                    m["Description"] as string ?? "",
                    ManagementDateTimeConverter.ToDateTime((string)m["CreationTime"])))
                .MaxBy(p => p.Sequence);
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    public RestorePointResult Create(string description)
    {
        if (!Elevation.IsElevated)
            return new(RestorePointStatus.NotAdmin, "Creating a restore point needs administrator rights.");

        var before = GetLatest();
        uint code;
        try
        {
            using var cls = new ManagementClass(@"\\.\root\default:SystemRestore");
            var result = cls.InvokeMethod("CreateRestorePoint", [description, ModifySettings, BeginSystemChange]);
            code = Convert.ToUInt32(result);
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return new(RestorePointStatus.Failed, $"Windows couldn't create a restore point: {e.Message}");
        }

        var after = GetLatest();
        return Classify(code, before, after, DateTime.Now);
    }

    /// <summary>Works out what really happened (separate so it can be tested without admin).</summary>
    public static RestorePointResult Classify(uint code, RestorePoint? before, RestorePoint? after, DateTime now)
    {
        if (after is not null && (before is null || after.Sequence > before.Sequence))
            return new(RestorePointStatus.Created, $"Restore point created ({after.Created:g}).", after);

        if (code is 1058 or 0x80070422) // service disabled
            return new(RestorePointStatus.ProtectionOff, "System Restore is turned off on this PC. Turn on System Protection for drive C: to use restore points.");

        if (after is not null && now - after.Created < TimeSpan.FromHours(24))
            return new(RestorePointStatus.RecentExists,
                $"Windows allows one restore point per 24 hours, so it reused the one from {after.Created:g} (\"{after.Description}\"). That one already covers this change.", after);

        if (code == 0)
            return new(RestorePointStatus.ProtectionOff, "Windows didn't create a restore point. System Protection is probably off for drive C:.");

        return new(RestorePointStatus.Failed, $"Windows couldn't create a restore point (error 0x{code:X}).");
    }
}
