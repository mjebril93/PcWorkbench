using System.Collections.ObjectModel;
using System.Windows;
using PcWorkbench.Core.Alerts;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.Services;

/// <summary>
/// Runs for the app's lifetime: keeps the sensor service polling, updates the tray icon and raises
/// notifications through <see cref="TrayService"/> when the evaluator says so.
/// </summary>
public sealed class AlertService : IDisposable
{
    private const int MaxHistory = 30;

    private readonly IHardwareMonitorService _monitor;
    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly TempAlertEvaluator _evaluator = new();
    private DateTime? _pausedUntil;
    private bool _acquired;

    public ObservableCollection<TempAlert> History { get; } = [];

    public event EventHandler? ShowMonitorRequested;

    public AlertService(IHardwareMonitorService monitor, ISettingsStore settings, TrayService tray)
    {
        _monitor = monitor;
        _settings = settings;
        _tray = tray;
        _tray.PauseToggled += (_, paused) => _pausedUntil = paused ? DateTime.Now.AddHours(1) : null;
        _settings.Changed += (_, _) => Application.Current?.Dispatcher.InvokeAsync(SyncPolling);
        _monitor.Updated += (_, snap) => Application.Current?.Dispatcher.InvokeAsync(() => OnSnapshot(snap));
    }

    public bool IsPaused => _pausedUntil is { } until && DateTime.Now < until;

    public void Start() => SyncPolling();

    /// <summary>Sensors only need to run in the background when the tray shows temps or alerts are on.</summary>
    private void SyncPolling()
    {
        var s = _settings.Current;
        bool needed = s.AlertsEnabled || s.ShowTempInTrayIcon;
        if (needed && !_acquired) { _monitor.AcquireBackground(); _acquired = true; }
        else if (!needed && _acquired)
        {
            _monitor.ReleaseBackground();
            _acquired = false;
            _tray.Update("PW", TempLevel.Unknown, "PcWorkbench");
        }
    }

    private void OnSnapshot(HardwareSnapshot snapshot)
    {
        var s = _settings.Current;
        var readings = TempAlertEvaluator.ReadingsFrom(snapshot);
        UpdateTray(readings, s);

        if (_pausedUntil is { } until && DateTime.Now >= until)
        {
            _pausedUntil = null;
            _tray.IsPaused = false;
        }
        if (!s.AlertsEnabled || IsPaused) return;

        foreach (var alert in _evaluator.Evaluate(DateTime.Now, readings, s))
            Raise(alert);
    }

    public void SendTestAlert() =>
        _tray.Notify("PcWorkbench test alert", "Notifications work. You'll see one like this when a part runs too hot.", warning: false);

    private void Raise(TempAlert a)
    {
        History.Insert(0, a);
        while (History.Count > MaxHistory) History.RemoveAt(History.Count - 1);

        string what = a.Source switch { TempSource.Cpu => "CPU", TempSource.Gpu => "GPU", _ => "Drive" };
        string title = a.IsReminder ? $"{what} is still running hot" : $"{what} is running hot";
        string text = $"{a.Name} is at {a.TempC:0} °C (your limit is {a.LimitC} °C). " +
                      (a.Source == TempSource.Drive ? "Check airflow around the drive." : "Check fans, dust and what's running.");
        _tray.Notify(title, text, warning: true, () => ShowMonitorRequested?.Invoke(this, EventArgs.Empty));
    }

    private void UpdateTray(IReadOnlyList<TempReading> readings, AppSettings s)
    {
        string F(float? t) => t is float v ? $"{v:0}°C" : "n/a";
        var cpu = readings.First(r => r.Source == TempSource.Cpu);
        var gpu = readings.First(r => r.Source == TempSource.Gpu);
        var drives = readings.Where(r => r.Source == TempSource.Drive && r.TempC is not null).ToList();

        string tooltip = $"PcWorkbench\nCPU {F(cpu.TempC)} · GPU {F(gpu.TempC)}" +
                         (drives.Count > 0 ? $" · Drive {F(drives.Max(d => d.TempC))}" : "") +
                         (IsPaused ? "\nAlerts paused" : !s.AlertsEnabled ? "\nAlerts off" : "");

        if (!s.ShowTempInTrayIcon)
        {
            _tray.Update("PW", TempLevel.Unknown, tooltip);
            return;
        }
        // Show CPU if we can read it, otherwise GPU. Colour reflects the hottest part relative to its limit.
        var shown = cpu.TempC is not null ? cpu : gpu;
        string text = shown.TempC is float t ? $"{Math.Min(t, 199):0}" : "PW";
        _tray.Update(text, Level(readings, s), tooltip);
    }

    private static TempLevel Level(IReadOnlyList<TempReading> readings, AppSettings s)
    {
        var level = TempLevel.Unknown;
        foreach (var r in readings)
        {
            if (r.TempC is not float t) continue;
            int limit = TempAlertEvaluator.Limit(r.Source, s);
            var l = t >= limit ? TempLevel.Hot : t >= limit - 10 ? TempLevel.Warm : TempLevel.Normal;
            if (l > level) level = l;
        }
        return level;
    }

    public void Dispose()
    {
        if (_acquired) _monitor.ReleaseBackground();
    }
}
