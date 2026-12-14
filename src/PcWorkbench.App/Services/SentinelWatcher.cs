using System.IO;
using System.Windows;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.Services;

/// <summary>
/// Runs Sentinel checks in the background: shortly after PcWorkbench starts, then every 15 minutes, for as long as
/// it runs (including in the tray). Notifies about new ways for programs to run automatically.
/// </summary>
public sealed class SentinelWatcher : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(90);

    private readonly SentinelEngine _engine;
    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;

    public SentinelWatcher(SentinelEngine engine, ISettingsStore settings, TrayService tray)
    {
        _engine = engine;
        _settings = settings;
        _tray = tray;
    }

    public event EventHandler? ShowRequested;
    public event EventHandler<SentinelCheck>? Checked;

    public bool IsChecking { get; private set; }

    public void Start()
    {
        _timer = new Timer(_ => _ = TickAsync(), null, FirstDelay, Interval);
    }

    private async Task TickAsync()
    {
        if (!_settings.Current.SentinelEnabled) return;
        await CheckNowAsync(notify: true);
    }

    /// <summary>Runs a check off the UI thread. Concurrent calls wait for the running one instead of doubling up.</summary>
    public async Task<SentinelCheck?> CheckNowAsync(bool notify)
    {
        if (!await _gate.WaitAsync(0))
        {
            await _gate.WaitAsync();
            _gate.Release();
            return null;
        }
        try
        {
            IsChecking = true;
            var result = await Task.Run(_engine.Check);
            if (notify && _settings.Current.SentinelNotify) Notify(result);
            Application.Current?.Dispatcher.BeginInvoke(() => Checked?.Invoke(this, result));
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // couldn't save the baseline this time; try again next round
        }
        finally
        {
            IsChecking = false;
            _gate.Release();
        }
    }

    private void Notify(SentinelCheck result)
    {
        // Windows' own housekeeping (and tasks only renewed with a new ID) never pops up.
        var notable = SentinelExplainer.Group(result.NewChanges)
            .Where(e => !e.Renewed && e.Change.IsNotable)
            .Select(e => (e.Change, X: SentinelExplainer.Explain(e)))
            .Where(x => x.X.Verdict != Verdict.Routine)
            .OrderByDescending(x => x.X.Verdict)
            .ToList();
        if (notable.Count == 0) return;
        string title = notable.Count == 1 ? $"Sentinel: {notable[0].Change.Title.ToLowerInvariant()}" : $"Sentinel: {notable.Count} changes";
        string text = string.Join("\n", notable.Take(3).Select(x => $"{x.Change.Title}: {x.X.Name}"
                          + (x.X.Verdict >= Verdict.WorthALook ? $" ({SentinelExplainer.VerdictLabel(x.X.Verdict).ToLowerInvariant()})" : ""))) +
                      (notable.Count > 3 ? $"\n…and {notable.Count - 3} more" : "") + "\nClick to review.";
        Application.Current?.Dispatcher.BeginInvoke(() =>
            _tray.Notify(title, text, warning: notable.Any(x => x.X.Verdict == Verdict.Check),
                () => ShowRequested?.Invoke(this, EventArgs.Empty)));
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _gate.Dispose();
    }
}
