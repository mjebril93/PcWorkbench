using System.IO;
using PcWorkbench.Core.AppUpdates;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Cleaner;
using PcWorkbench.Core.Drivers;
using PcWorkbench.Core.Drives;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Health;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.Services;

/// <summary>
/// The Dashboard's health check: asks every part of PcWorkbench at once what it sees. Only looks. A check that fails
/// or takes too long is listed as "not checked" and never holds up the rest.
/// </summary>
public sealed class HealthCheckService(IDriveHealthService drives, IJunkScanner junk, CrashService crashes, IHardwareMonitorService monitor,
    CoolingWatcher cooling, BootService boot, SentinelEngine sentinel, IAppUpdater apps, IDriverService drivers, IBatteryService batteries, ISettingsStore settings)
{
    private static readonly TimeSpan Local = TimeSpan.FromSeconds(60), Online = TimeSpan.FromSeconds(120);

    public HealthReport? Last { get; private set; }

    /// <summary>Runs every check. <paramref name="progress"/> gets (finished, total, what's still running).</summary>
    public async Task<HealthReport> RunAsync(IProgress<(int Done, int Total, string Waiting)>? progress = null)
    {
        var s = settings.Current;
        (string Area, string? Page, TimeSpan Limit, Func<CancellationToken, Task<IEnumerable<HealthFinding>>> Run)[] checks =
        [
            ("Drive health", "DriveHealth", Local, Do(() => HealthRules.Drives(drives.GetDrives()))),
            ("Free space", "DiskUsage", Local, Do(() => HealthRules.Space(FixedDrives(), SystemDrive))),
            ("Junk", "Cleaner", Local, async ct => [HealthRules.Junk(await JunkAsync(s.JunkMinAgeDays, ct))]),
            ("Crashes", "Crashes", Local, async _ =>
            {
                await crashes.RefreshAsync();
                return [HealthRules.Crashes(crashes.Since(DateTime.Now.AddDays(-7)), crashes.GraphicsDriver)];
            }),
            ("Temperature", "Monitor", Local, async ct => [HealthRules.Heat(await TemperaturesAsync(ct), s.CpuLimitC, s.GpuLimitC)]),
            ("Cooling", "Monitor", Local, async _ =>
            {
                if (cooling.Verdicts.Count == 0) await cooling.RefreshAsync();
                return HealthRules.Cooling(cooling.Verdicts);
            }),
            ("Start-up", "Startup", Local, Do(() => [BootService.CanRead ? HealthRules.StartUp(boot.Get(), DateTime.Now)
                : HealthRules.NotChecked("Start-up", "needs administrator.", "Startup")])),
            ("Changes", "Sentinel", Local, Do(() => [s.SentinelEnabled ? HealthRules.Changes(Unseen())
                : HealthRules.NotChecked("Changes", "Sentinel is switched off.", "Sentinel")])),
            ("App updates", "AppUpdates", Online, async ct =>
            {
                if (!apps.IsAvailable) return [HealthRules.NotChecked("App updates", "winget isn't installed.", "AppUpdates")];
                var found = await apps.ScanAsync(ct);
                return [HealthRules.AppUpdates(found.Where(u => !s.IgnoredAppUpdates.Contains(u.Id, StringComparer.OrdinalIgnoreCase)).ToList())];
            }),
            ("Drivers", "Drivers", Online, Do(() => [HealthRules.DriverUpdates(drivers.SearchUpdates().Count)])),
            ("Battery", "Battery", Local, Do(() => batteries.HasBattery ? HealthRules.Batteries(batteries.GetBatteries()) : [])),
            ("Restart", null, Local, Do(() => HealthRules.Uptime(TimeSpan.FromMilliseconds(Environment.TickCount64)) is { } u ? [u] : [])),
        ];

        var waiting = checks.Select(c => c.Area).ToList();
        void Tell() { lock (waiting) progress?.Report((checks.Length - waiting.Count, checks.Length, string.Join(", ", waiting.Take(3)).ToLowerInvariant())); }
        Tell();
        var results = await Task.WhenAll(checks.Select(async c =>
        {
            IEnumerable<HealthFinding> found;
            using var cts = new CancellationTokenSource();
            try { found = (await Task.Run(() => c.Run(cts.Token)).WaitAsync(c.Limit)).ToList(); }
            catch (TimeoutException)
            {
                cts.Cancel();
                found = [HealthRules.NotChecked(c.Area, "took too long to answer.", c.Page)];
            }
            catch (Exception e) when (e is not OutOfMemoryException) { found = [HealthRules.NotChecked(c.Area, "couldn't be checked. " + e.Message, c.Page)]; }
            lock (waiting) waiting.Remove(c.Area);
            Tell();
            return found;
        }));
        return Last = HealthRules.Report(results.SelectMany(r => r), DateTime.Now);
    }

    private static Func<CancellationToken, Task<IEnumerable<HealthFinding>>> Do(Func<IEnumerable<HealthFinding>> check) => _ => Task.FromResult(check());

    public static string SystemDrive => Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!.TrimEnd('\\');

    public static IReadOnlyList<(string Name, long Free, long Total)> FixedDrives()
    {
        var list = new List<(string, long, long)>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady) list.Add((d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>What the Junk cleaner ticks by itself, at the user's chosen age.</summary>
    private async Task<long> JunkAsync(int days, CancellationToken ct)
    {
        long total = 0;
        foreach (var c in junk.GetCategories().Where(c => c.SelectedByDefault && (!c.RequiresAdmin || Core.SystemInfo.Elevation.IsElevated)))
            total += (await junk.ScanAsync(c.OlderThan(TimeSpan.FromDays(days)), ct)).TotalBytes;
        return total;
    }

    private async Task<HeadlineReadings> TemperaturesAsync(CancellationToken ct)
    {
        monitor.Acquire();
        try
        {
            var asked = DateTime.Now;
            for (int i = 0; i < 40 && monitor.Latest.Timestamp < asked; i++) await Task.Delay(250, ct);
            return monitor.Latest.Headline;
        }
        finally { monitor.Release(); }
    }

    private IReadOnlyList<(string, Verdict)> Unseen() => SentinelExplainer.Group(sentinel.Changes)
        .Where(e => !e.Acknowledged).Select(e => SentinelExplainer.Explain(e))
        .Where(x => x.Verdict != Verdict.Routine).Select(x => (x.Name, x.Verdict)).ToList();
}
