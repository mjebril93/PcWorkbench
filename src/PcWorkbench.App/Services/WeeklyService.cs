using System.IO;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Timeline;
using PcWorkbench.Core.Weekly;

namespace PcWorkbench.App.Services;

/// <summary>
/// Builds the weekly summary from PcWorkbench's own records (nothing new is measured), and shows it as one
/// notification on Sunday evening, or the next time the PC is on if it was off then. Each week is shown once.
/// </summary>
public sealed class WeeklyService : IDisposable
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly CrashService _crashes;
    private readonly SentinelEngine _sentinel;
    private readonly CoolingWatcher _cooling;
    private readonly TimelineStore _timeline;
    private readonly EnergyRecorder _energy;
    private readonly GameWatcher _games;
    private readonly BootService _boot;
    private Timer? _timer;
    private int _checking;

    public WeeklyService(ISettingsStore settings, TrayService tray, CrashService crashes, SentinelEngine sentinel, CoolingWatcher cooling,
        TimelineStore timeline, EnergyRecorder energy, GameWatcher games, BootService boot)
    {
        _settings = settings;
        _tray = tray;
        _crashes = crashes;
        _sentinel = sentinel;
        _cooling = cooling;
        _timeline = timeline;
        _energy = energy;
        _games = games;
        _boot = boot;
    }

    /// <summary>The notification was clicked: show the summary (on the Dashboard), for the given week.</summary>
    public event EventHandler<DateTime>? ShowRequested;

    public void Start() => _timer = new Timer(_ => _ = CheckAsync(), null, FirstDelay, Interval);

    /// <summary>The summary of the week starting <paramref name="monday"/>, up to now if it's this week.</summary>
    public async Task<WeekReport> BuildAsync(DateTime monday)
    {
        if (!_crashes.HasData) await _crashes.RefreshAsync();
        return await Task.Run(() => Build(monday));
    }

    /// <summary>The same, straight away from what's already loaded (for the command bar).</summary>
    public WeekReport Build(DateTime monday)
    {
        {
            var to = monday.AddDays(7);
            var now = DateTime.Now;
            var minutes = new List<TimelineSample>();
            for (var d = monday; d < to && d <= now.Date; d = d.AddDays(1)) minutes.AddRange(_timeline.ReadDay(d));

            var changes = SentinelExplainer.Group(_sentinel.Changes)
                .Where(e => e.Change.Time >= monday && e.Change.Time < to)
                .Select(e => (Entry: e, Why: SentinelExplainer.Explain(e)))
                .Where(x => x.Why.Verdict != Verdict.Routine)
                .Select(x => (x.Why.Name, x.Why.Verdict)).ToList();

            var cooling = _cooling.Verdicts.Where(v => v.Status == CoolingStatus.CheckCooling).Select(v => v.Title + ".").ToList();
            var drives = new List<(string, long, long)>();
            try
            {
                drives.AddRange(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                    .Select(d => (d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)));
            }
            catch (IOException) { }

            var inputs = new WeekInputs
            {
                Crashes = _crashes.Since(monday),
                GraphicsDriver = _crashes.GraphicsDriver,
                Changes = changes,
                CoolingProblems = cooling,
                Minutes = minutes,
                // Drive space is only "now"; it belongs in this week's summary, not an older one.
                Drives = now < to ? drives : [],
                Energy = _energy.Store.Days(monday),
                Price = _energy.Price,
                Currency = _energy.Currency,
                Games = _games.Store.All,
                Boot = BootService.CanRead ? _boot.Get() : null,
            };
            return WeeklySummary.Build(monday, to, inputs);
        }
    }

    private async Task CheckAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            var s = _settings.Current;
            if (!s.WeeklySummaryEnabled) return;
            if (WeeklySummary.DueWeek(DateTime.Now, s.WeeklySummaryShown) is not { } week) return;
            // First run: don't greet a new install with an almost empty summary of last week.
            if (s.WeeklySummaryShown is null && week < WeeklySummary.WeekStart(DateTime.Now))
            {
                _settings.Update(x => x.WeeklySummaryShown = week);
                return;
            }
            var report = await BuildAsync(week);
            _settings.Update(x => x.WeeklySummaryShown = week);
            _tray.Notify($"Your week ({report.Range})", report.Headline, warning: report.ProblemCount > 0,
                () => ShowRequested?.Invoke(this, week));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    public void Dispose() => _timer?.Dispose();
}
