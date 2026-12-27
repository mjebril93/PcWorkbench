using System.IO;
using System.Windows;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.DiskUsage;
using PcWorkbench.Core.Health;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.Services;

/// <summary>
/// Looks at the free space of every drive twice an hour. When one gets nearly full it finds out what was added lately
/// and shows one notification; it speaks up again only if the drive gets almost full, or fills up again later.
/// </summary>
public sealed class LowSpaceWatcher(ISettingsStore settings, IFolderScanner scanner, TrayService tray) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private Timer? _timer;
    private int _checking;

    /// <summary>The notification was clicked; the argument is the drive, "C:\".</summary>
    public event EventHandler<string>? ShowRequested;

    /// <summary>Test copies only: a folder to treat as a drive with 4% left.</summary>
    private static string? Sample => Environment.GetEnvironmentVariable("PCWORKBENCH_LOW_SPACE") is { Length: > 0 } f && Directory.Exists(f) ? f : null;

    public void Start() => _timer = new Timer(_ => _ = CheckAsync(), null, Sample is null ? TimeSpan.FromMinutes(5) : TimeSpan.FromSeconds(3), TimeSpan.FromMinutes(30));

    private async Task CheckAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            if (!settings.Current.LowSpaceAlert) return;
            var drives = Sample is { } f ? [(Name: f, Free: 40L << 30, Total: 1000L << 30)] : HealthCheckService.FixedDrives();
            foreach (var (name, free, total) in drives)
            {
                string was = settings.Current.LowSpaceTold.GetValueOrDefault(name, "");
                var (told, notify) = LowSpace.Next(Enum.TryParse<SpaceLevel>(was, out var l) ? l : SpaceLevel.Ok, free, total);
                string now = told == SpaceLevel.Ok ? "" : told.ToString();
                if (now != was)
                    settings.Update(s =>
                    {
                        var next = new Dictionary<string, string>(s.LowSpaceTold);
                        if (now.Length == 0) next.Remove(name); else next[name] = now;
                        s.LowSpaceTold = next;
                    });
                if (notify) await TellAsync(name, free, told);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { }
        finally { _checking = 0; }
    }

    private async Task TellAsync(string drive, long free, SpaceLevel level)
    {
        string root = drive.EndsWith(':') ? drive + "\\" : drive;
        string? added = null;
        try
        {
            var scan = await scanner.ScanAsync(root, null, _stop.Token);
            var top = RecentGrowth.Find(scan.Root, max: 2);
            if (top.Count > 0) added = $"Added most in the last {RecentGrowth.Days} days: " + string.Join(", ", top.Select(g => $"{g.Name} ({ByteSize.Format(g.Added)})")) + ".";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _ = Application.Current?.Dispatcher.BeginInvoke(() =>
            tray.Notify($"Drive {drive} is {(level == SpaceLevel.Critical ? "almost" : "nearly")} full",
                $"{ByteSize.Format(free)} left. {added}".TrimEnd() + "\nClick to see what takes up the space.", warning: true, () => ShowRequested?.Invoke(this, root)));
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _stop.Cancel();
    }
}
