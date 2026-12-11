using System.Windows;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.Services;

/// <summary>
/// Looks for new blue screens shortly after PcWorkbench starts (usually right after the restart that followed one),
/// then every hour. Shows one notification per new blue screen, naming the likely cause.
/// </summary>
public sealed class CrashWatcher : IDisposable
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly CrashService _crashes;
    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private Timer? _timer;
    private int _running;

    public CrashWatcher(CrashService crashes, ISettingsStore settings, TrayService tray)
    {
        _crashes = crashes;
        _settings = settings;
        _tray = tray;
    }

    public event EventHandler? ShowRequested;

    public void Start() => _timer = new Timer(_ => Check(), null, FirstDelay, Interval);

    private void Check()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        try
        {
            // The first time, look back a day so a crash just before installing PcWorkbench is still reported.
            var since = _settings.Current.BlueScreenSeen ?? DateTime.Now.AddDays(-1);
            var fresh = CrashReader.ReadBlueScreens(since).Where(r => r.Time > since).ToList();
            if (fresh.Count == 0)
            {
                if (_settings.Current.BlueScreenSeen is null) _settings.Update(s => s.BlueScreenSeen = DateTime.Now);
                return;
            }
            _settings.Update(s => s.BlueScreenSeen = fresh.Max(r => r.Time));
            if (!_settings.Current.AlertsEnabled) return;

            var group = CrashExplainer.Group(fresh, _crashes.GraphicsDriver).First();
            var stop = StopCodes.Lookup(fresh[0].StopCode ?? 0);
            string title = fresh.Count == 1 ? "Your PC had a blue screen" : $"Your PC had {fresh.Count} blue screens";
            string cause = group.Culprit is { Role: not ModuleRole.Windows } c
                ? $"{(group.CulpritIsGuess ? "Probably caused" : "Caused")} by {c.Friendly}."
                : stop.Meaning;
            string text = $"{(StopCodes.IsKnown(stop.Code) ? stop.Name : "Stop code " + stop.Hex)}. {cause}\nClick to see what to do.";
            Application.Current?.Dispatcher.BeginInvoke(() =>
                _tray.Notify(title, text, warning: true, () => ShowRequested?.Invoke(this, EventArgs.Empty)));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException) { }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
        }
    }

    public void Dispose() => _timer?.Dispose();
}
