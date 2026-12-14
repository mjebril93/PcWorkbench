using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using PcWorkbench.App.ViewModels;
using PcWorkbench.Core.Install;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.App.Services;

/// <summary>
/// Once a day asks GitHub whether a newer PcWorkbench has been released, tells the user once per version, and on
/// request downloads it, checks its fingerprint and swaps it in for the running copy. Only reads from GitHub; nothing
/// about the PC is sent.
/// </summary>
public sealed partial class UpdateService : ObservableObject, IDisposable
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan Tick = TimeSpan.FromHours(1);
    public static readonly TimeSpan CheckEvery = TimeSpan.FromDays(1);

    private readonly ISettingsStore _settings;
    private readonly TrayService _tray;
    private readonly SelfInstaller _installer;
    private readonly Updater _updater;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;

    public UpdateService(ISettingsStore settings, TrayService tray, SelfInstaller installer)
    {
        _settings = settings;
        _tray = tray;
        _installer = installer;
        string folder = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
            ? Path.Combine(dir, "updates")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "updates");
        _updater = new Updater(folder, Environment.GetEnvironmentVariable("PCWORKBENCH_UPDATE_FEED") is { Length: > 0 } feed ? feed : null,
            version: InstallViewModel.Version);
    }

    /// <summary>A newer release than this one, once a check found it (also when the user skipped it).</summary>
    [ObservableProperty] private ReleaseInfo? _newer;
    [ObservableProperty] private bool _checking;
    [ObservableProperty] private string? _lastError;

    public event EventHandler? ShowRequested;

    public DateTime? LastChecked => _settings.Current.UpdateLastCheck;
    public bool IsSkipped(ReleaseInfo r) => string.Equals(_settings.Current.UpdateSkipped, r.Tag, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether this copy can replace itself: a published single-file PcWorkbench.exe. Developer builds (and copies
    /// running under another name) get a link to the release page instead.
    /// </summary>
    public static bool CanUpdateHere =>
        Environment.ProcessPath is { } exe
        && Path.GetFileName(exe).Equals(ReleaseFeed.ExeName, StringComparison.OrdinalIgnoreCase)
        && (string.IsNullOrEmpty(typeof(App).Assembly.Location) || Environment.GetEnvironmentVariable("PCWORKBENCH_UPDATE_FEED") is { Length: > 0 });

    public void Start()
    {
        _ = Task.Run(() =>
        {
            _updater.CleanUp(Environment.ProcessPath);
            // After an update the installed copy's entry in Settings → Apps shows the new version.
            try
            {
                if (_installer.IsRunningFromInstallFolder(Environment.ProcessPath) && _installer.InstalledVersion != InstallViewModel.Version)
                    _installer.RecordVersion(InstallViewModel.Version);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        });
        _timer = new Timer(_ => _ = OnTickAsync(), null, FirstDelay, Tick);
    }

    private async Task OnTickAsync()
    {
        var s = _settings.Current;
        if (!s.UpdateCheckEnabled) return;
        if (s.UpdateLastCheck is { } last && DateTime.Now - last < CheckEvery && last <= DateTime.Now) return;
        await CheckAsync(notify: true);
    }

    /// <summary>Asks GitHub now. Returns a line for the user.</summary>
    public async Task<string> CheckAsync(bool notify)
    {
        if (!await _gate.WaitAsync(0)) return "Already checking…";
        OnUi(() => Checking = true);
        try
        {
            ReleaseInfo? latest;
            try
            {
                latest = await _updater.GetLatestAsync(CancellationToken.None);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
            {
                OnUi(() => LastError = "Couldn't reach GitHub to check for updates. It'll try again later.");
                return "Couldn't reach GitHub to check for updates.";
            }
            _settings.Update(x => x.UpdateLastCheck = DateTime.Now);
            var newer = latest is not null && ReleaseFeed.IsNewer(latest, InstallViewModel.Version) ? latest : null;
            OnUi(() =>
            {
                LastError = null;
                Newer = newer;
                OnPropertyChanged(nameof(LastChecked));
            });
            if (newer is null) return $"PcWorkbench is up to date ({InstallViewModel.Version}).";

            if (notify && !IsSkipped(newer) && !string.Equals(_settings.Current.UpdateNotified, newer.Tag, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Update(x => x.UpdateNotified = newer.Tag);
                OnUi(() => _tray.Notify($"PcWorkbench {newer.Version.ToString(3)} is out",
                    "Click to see what's new and update.", warning: false, () => ShowRequested?.Invoke(this, EventArgs.Empty)));
            }
            return $"PcWorkbench {newer.Version.ToString(3)} is out (you have {InstallViewModel.Version}). Update it in Settings.";
        }
        finally
        {
            OnUi(() => Checking = false);
            _gate.Release();
        }
    }

    public void Skip(ReleaseInfo r)
    {
        _settings.Update(x => x.UpdateSkipped = r.Tag);
        OnPropertyChanged(nameof(Newer));
    }

    /// <summary>Downloads and checks the new version. Returns the checked file; throws with a plain message on failure.</summary>
    public Task<string> DownloadAsync(ReleaseInfo r, IProgress<(long Done, long Total)> progress, CancellationToken ct) =>
        Task.Run(() => _updater.DownloadAsync(r, progress, ct), ct);

    /// <summary>Swaps the checked download in for the running exe, starts it and closes this copy.</summary>
    public void InstallAndRestart(string downloaded)
    {
        string exe = Environment.ProcessPath!;
        Updater.Swap(exe, downloaded);
        try { File.Delete(downloaded); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Process.Start(new ProcessStartInfo(exe, App.RestartedArg) { UseShellExecute = true });
        ((App)Application.Current).ExitApp();
    }

    public static void OpenPage(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

    private static void OnUi(Action a)
    {
        if (Application.Current?.Dispatcher is { } d && !d.CheckAccess()) d.BeginInvoke(a);
        else a();
    }

    public void Dispose() => _timer?.Dispose();
}
