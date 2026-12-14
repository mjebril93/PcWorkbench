using System.IO;
using System.Text.Json;
using System.Windows;
using PcWorkbench.Core.Boot;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.Services;

/// <summary>
/// Reads Windows' start-up measurements (administrator only) for the Startup apps card and the command bar, and a
/// few minutes after PcWorkbench starts, checks whether the latest start was clearly slower than usual: then one
/// notification naming the likely culprit, at most once a week.
/// </summary>
public sealed class BootService : IDisposable
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(5);   // Windows writes its measurements after the start has settled
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan AlertGap = TimeSpan.FromDays(7);
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly Lock _gate = new();
    private (DateTime At, BootHistory History)? _cache;
    private Timer? _timer;
    private int _checking;

    public BootService(ISettingsStore settings, TrayService tray)
    {
        _settings = settings;
        _tray = tray;
    }

    public event EventHandler? ShowRequested;

    /// <summary>Test copies only: a JSON file of sample starts to show instead of the PC's own.</summary>
    private static string? SampleFile =>
        Environment.GetEnvironmentVariable("PCWORKBENCH_BOOT_SAMPLES") is { Length: > 0 } f && File.Exists(f) ? f : null;

    /// <summary>Windows only lets administrators read the start-up measurements.</summary>
    public static bool CanRead => Elevation.IsElevated || SampleFile is not null;

    /// <summary>The last 90 days of starts, newest first. Empty when not allowed or nothing is recorded.</summary>
    public BootHistory Get(bool fresh = false)
    {
        lock (_gate)
        {
            if (!fresh && _cache is { } c && DateTime.Now - c.At < CacheFor) return c.History;
        }
        var history = Load();
        lock (_gate) _cache = (DateTime.Now, history);
        return history;
    }

    private static BootHistory Load()
    {
        if (SampleFile is { } file)
        {
            try
            {
                return JsonSerializer.Deserialize<BootHistory>(File.ReadAllText(file)) is { } h
                    ? h with { Boots = h.Boots.OrderByDescending(b => b.Start).ToList() }
                    : BootHistory.Empty;
            }
            catch (Exception e) when (e is IOException or JsonException) { return BootHistory.Empty; }
        }
        if (!Elevation.IsElevated) return BootHistory.Empty;
        try { return BootReader.Read(DateTime.Now.AddDays(-90)); }
        catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException or IOException) { return BootHistory.Empty; }
    }

    public void Start()
    {
        if (!CanRead) return;
        _timer = new Timer(_ => Check(), null, FirstDelay, Interval);
    }

    private void Check()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            var h = Get(fresh: true);
            if (h.Boots.Count == 0) return;
            var last = h.Boots[0];
            var s = _settings.Current;
            if (s.BootSeen is { } seen && last.Start <= seen) return;
            _settings.Update(x => x.BootSeen = last.Start);
            if (s.BootSeen is null) return;   // first run: just remember where we are

            double? usual = BootAnalysis.UsualBefore(last, h);
            if (!BootAnalysis.IsClearlySlower(last, usual)) return;
            if (!s.AlertsEnabled || s.BootAlertShown is { } shown && DateTime.Now - shown < AlertGap) return;
            _settings.Update(x => x.BootAlertShown = DateTime.Now);

            string text = $"Windows took {BootAnalysis.Duration(last.TotalMs)} to start, {BootAnalysis.Duration(last.TotalMs - usual!.Value)} slower than usual.";
            if (BootAnalysis.CulpritsOf(last, h).FirstOrDefault(c => c.DelayMs >= 1000) is { } worst)
                text += $" Slowest: {worst.Friendly} (+{BootAnalysis.Duration(worst.DelayMs)}).";
            Application.Current?.Dispatcher.BeginInvoke(() =>
                _tray.Notify("Your PC was slow to start", text + "\nClick to see what to do.", warning: false,
                    () => ShowRequested?.Invoke(this, EventArgs.Empty)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally
        {
            _checking = 0;
        }
    }

    public void Dispose() => _timer?.Dispose();
}
