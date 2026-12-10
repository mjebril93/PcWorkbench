using System.Management;
using System.Runtime.InteropServices;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.Core.Drivers;

public sealed record InstalledDriver(
    string Device,
    string? Class,
    string? Version,
    DateTime? Date,
    string? Provider,
    string? Manufacturer,
    string? InfName,
    bool IsSigned)
{
    /// <summary>Installed from a vendor package (oemNN.inf) rather than built into Windows.</summary>
    public bool IsThirdParty => InfName?.StartsWith("oem", StringComparison.OrdinalIgnoreCase) == true;
}

public sealed record DriverUpdate(string Id, string Title, string? Class, string? Manufacturer, string? Model, DateTime? Date, long? SizeBytes, bool NeedsEula);

public enum DriverInstallStatus { Installed, Failed, NeedsEula }

public sealed record DriverInstallResult(string Title, DriverInstallStatus Status, string? Error);

public sealed record DriverInstallSummary(IReadOnlyList<DriverInstallResult> Results, bool RebootRequired);

public interface IDriverService
{
    IReadOnlyList<InstalledDriver> GetInstalled();
    IReadOnlyList<DriverUpdate> SearchUpdates();
    DriverInstallSummary Install(IReadOnlyList<string> updateIds, IProgress<string>? progress = null);
}

/// <summary>
/// Installed drivers from WMI; updates only from Windows Update (the Windows Update Agent COM API), so everything
/// offered is signed and matched to this PC's hardware by Microsoft.
/// </summary>
public sealed class DriverService : IDriverService
{
    private readonly Dictionary<string, object> _lastSearch = [];   // UpdateID -> IUpdate COM object
    private readonly Lock _lock = new();

    public IReadOnlyList<InstalledDriver> GetInstalled() =>
        Wmi.Query(@"root\cimv2", "SELECT DeviceName, DeviceClass, DriverVersion, DriverDate, DriverProviderName, Manufacturer, InfName, IsSigned FROM Win32_PnPSignedDriver",
                m => m["DeviceName"] is string name && name.Length > 0
                    ? new InstalledDriver(name.Trim(), m.Str("DeviceClass"), m.Str("DriverVersion"), ParseDate(m["DriverDate"] as string),
                        m.Str("DriverProviderName"), m.Str("Manufacturer"), m.Str("InfName"), m["IsSigned"] as bool? ?? false)
                    : null)
            .OfType<InstalledDriver>()
            .DistinctBy(d => (d.Device, d.Version, d.InfName))
            .OrderBy(d => d.Class).ThenBy(d => d.Device)
            .ToList();

    private static DateTime? ParseDate(string? dmtf)
    {
        if (string.IsNullOrEmpty(dmtf)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(dmtf).Date; }
        catch (ArgumentException) { return null; }
    }

    public IReadOnlyList<DriverUpdate> SearchUpdates()
    {
        dynamic session = CreateCom("Microsoft.Update.Session");
        session.ClientApplicationID = "PcWorkbench";
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result;
        try
        {
            result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
        }
        catch (COMException e)
        {
            throw new InvalidOperationException(Explain(e.HResult), e);
        }

        var list = new List<DriverUpdate>();
        lock (_lock)
        {
            _lastSearch.Clear();
            int count = result.Updates.Count;
            for (int i = 0; i < count; i++)
            {
                dynamic u = result.Updates.Item(i);
                string id = u.Identity.UpdateID;
                _lastSearch[id] = u;
                DateTime? date = null;
                try { date = ((DateTime)u.DriverVerDate).Date; } catch (Exception) { }
                long? size = null;
                try { size = Convert.ToInt64(u.MaxDownloadSize); } catch (Exception) { }
                list.Add(new DriverUpdate(id, (string)u.Title, Safe(() => (string)u.DriverClass), Safe(() => (string)u.DriverManufacturer),
                    Safe(() => (string)u.DriverModel), date, size, !(bool)u.EulaAccepted));
            }
        }
        return list;
    }

    public DriverInstallSummary Install(IReadOnlyList<string> updateIds, IProgress<string>? progress = null)
    {
        if (!Elevation.IsElevated) throw new UnauthorizedAccessException("Installing drivers needs administrator rights.");

        var results = new List<DriverInstallResult>();
        dynamic collection = CreateCom("Microsoft.Update.UpdateColl");
        var chosen = new List<(string Title, dynamic Update)>();
        lock (_lock)
        {
            foreach (var id in updateIds)
            {
                if (!_lastSearch.TryGetValue(id, out var obj)) continue;
                dynamic u = obj;
                string title = u.Title;
                if (!(bool)u.EulaAccepted)
                {
                    // Accepting a licence is the user's decision: leave these to Settings > Windows Update.
                    results.Add(new(title, DriverInstallStatus.NeedsEula, "This update has a licence to accept. Install it from Settings > Windows Update > Optional updates."));
                    continue;
                }
                collection.Add(u);
                chosen.Add((title, u));
            }
        }
        if (chosen.Count == 0) return new DriverInstallSummary(results, false);

        dynamic session = CreateCom("Microsoft.Update.Session");
        session.ClientApplicationID = "PcWorkbench";
        try
        {
            progress?.Report($"Downloading {chosen.Count} driver update{(chosen.Count == 1 ? "" : "s")}…");
            dynamic downloader = session.CreateUpdateDownloader();
            downloader.Updates = collection;
            downloader.Download();

            progress?.Report("Installing… (devices may flicker or briefly disconnect)");
            dynamic installer = session.CreateUpdateInstaller();
            installer.Updates = collection;
            dynamic outcome = installer.Install();

            for (int i = 0; i < chosen.Count; i++)
            {
                dynamic r = outcome.GetUpdateResult(i);
                int code = r.ResultCode; // 2 = succeeded, 3 = succeeded with errors
                results.Add(code is 2 or 3
                    ? new DriverInstallResult(chosen[i].Title, DriverInstallStatus.Installed, null)
                    : new DriverInstallResult(chosen[i].Title, DriverInstallStatus.Failed, Explain((int)r.HResult)));
            }
            return new DriverInstallSummary(results, (bool)outcome.RebootRequired);
        }
        catch (COMException e)
        {
            foreach (var c in chosen) results.Add(new(c.Title, DriverInstallStatus.Failed, Explain(e.HResult)));
            return new DriverInstallSummary(results, false);
        }
    }

    private static object CreateCom(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId) ?? throw new InvalidOperationException("Windows Update isn't available on this PC."))!;

    private static string? Safe(Func<string?> f)
    {
        try { return string.IsNullOrWhiteSpace(f()) ? null : f()!.Trim(); }
        catch (Exception) { return null; }
    }

    public static string Explain(int hr) => unchecked((uint)hr) switch
    {
        0x8024402C or 0x80072EE7 or 0x80072EFD or 0x80072F8F => "Couldn't reach Windows Update. Check your internet connection.",
        0x8024002E => "Windows Update is managed by your organisation (WSUS) and doesn't offer drivers here.",
        0x80240016 => "Windows Update is busy installing something else. Try again in a few minutes.",
        0x80070422 => "The Windows Update service is turned off.",
        0x80240044 => "Installing drivers needs administrator rights.",
        0x80070005 => "Access denied. Restart PcWorkbench as administrator.",
        var code => $"Windows Update error 0x{code:X8}.",
    };
}
