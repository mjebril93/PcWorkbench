using System.IO;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Services;

/// <summary>
/// Keeps the year-long cooling history up to date from the Timeline and judges whether cooling is getting worse.
/// Runs shortly after start, then every 6 hours. Notifies at most once a week while cooling needs a look.
/// </summary>
public sealed class CoolingWatcher : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan NotifyEvery = TimeSpan.FromDays(7);

    private readonly TimelineStore _timeline;
    private readonly ThermalHistoryStore _history;
    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;

    public CoolingWatcher(TimelineStore timeline, ThermalHistoryStore history, ISettingsStore settings, TrayService tray)
    {
        _timeline = timeline;
        _history = history;
        _settings = settings;
        _tray = tray;
    }

    public event EventHandler? ShowRequested;

    public IReadOnlyList<CoolingVerdict> Verdicts { get; private set; } = [];
    public IReadOnlyList<MonthRise> Months { get; private set; } = [];

    public void Start() => _timer = new Timer(_ => _ = RefreshAsync(notify: true), null, FirstDelay, Interval);

    /// <summary>Updates the history and verdicts. Safe to call from the page; only the timer notifies.</summary>
    public async Task RefreshAsync(bool notify = false)
    {
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            await Task.Run(() =>
            {
                try { _history.UpdateFrom(_timeline, DateTime.Today); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                var days = _history.Read();
                var s = _settings.Current;
                Verdicts =
                [
                    CoolingAnalysis.Judge("CPU", days, d => d.Cpu, s.CpuLimitC - 5),
                    CoolingAnalysis.Judge("graphics card", days, d => d.Gpu, s.GpuLimitC - 5),
                ];
                Months = CoolingAnalysis.Months(days);
            });
            if (notify) MaybeNotify();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void MaybeNotify()
    {
        var bad = Verdicts.FirstOrDefault(v => v.Status == CoolingStatus.CheckCooling);
        if (bad is null || !_settings.Current.AlertsEnabled) return;
        if (_settings.Current.CoolingAlertShown is { } last && DateTime.Now - last < NotifyEvery) return;
        _settings.Update(s => s.CoolingAlertShown = DateTime.Now);
        string device = bad.Device == "CPU" ? "CPU" : "Graphics card";
        _tray.Notify($"{device} cooling is getting worse", bad.Title + ". Cleaning the dust usually fixes it.", warning: true,
            () => ShowRequested?.Invoke(this, EventArgs.Empty));
    }

    public void Dispose() => _timer?.Dispose();
}
