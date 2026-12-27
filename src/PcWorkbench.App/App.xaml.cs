using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcWorkbench.App.Services;
using PcWorkbench.App.Mouse;
using PcWorkbench.App.ViewModels;
using PcWorkbench.App.Views;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Cleaner;
using PcWorkbench.Core.DiskUsage;
using PcWorkbench.Core.Drives;
using PcWorkbench.Core.Drivers;
using PcWorkbench.Core.AppUpdates;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Timeline;
using PcWorkbench.Core.Tweaks;
using PcWorkbench.Core.Install;
using PcWorkbench.Core.WinServices;
using PcWorkbench.Core.Network;
using PcWorkbench.Core.CommandBar;
using PcWorkbench.App.CommandBar;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.Recovery;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Startup;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Abstractions;

namespace PcWorkbench.App;

public partial class App : Application
{
    /// <summary>Passed by "Restart as administrator", so the new copy waits for this one to close.</summary>
    public const string RestartedArg = "--restarted";

    // PCWORKBENCH_INSTANCE_SUFFIX (testing only) keeps a test copy apart from a copy the user is running.
    internal static readonly string InstanceSuffix = Environment.GetEnvironmentVariable("PCWORKBENCH_INSTANCE_SUFFIX") ?? "";
    private static readonly string MutexName = "PcWorkbench.SingleInstance" + InstanceSuffix;

    private IHost? _host;
    private Mutex? _instanceMutex;
    private readonly CancellationTokenSource _stopChannel = new();
    private bool _exiting;

    public static IServiceProvider Services => ((App)Current)._host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool startInTray = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);

        if (!TryBecomeOnlyInstance(e.Args, startInTray))
        {
            Shutdown();
            return;
        }

#if !DEBUG
        // The published exe starts as the current user (so right-click hand-offs never prompt); the first copy then
        // asks for admin. If the prompt is declined it carries on without admin, showing the banner.
        if (!Elevation.IsElevated && !e.Args.Contains(RestartedArg, StringComparer.OrdinalIgnoreCase)
            && Elevation.TryRestartElevated(string.Join(" ", e.Args.Append(RestartedArg).Select(QuoteArg))))
        {
            ReleaseInstance();
            Shutdown();
            return;
        }
#endif

        // A backup chosen before the restart is loaded here, while nothing has the settings open yet.
        BackupViewModel.AtStart = Core.Backup.SettingsBackup.RunPending(BackupViewModel.Places, Environment.MachineName, BackupViewModel.Version, DateTime.Now);

        _host = Host.CreateDefaultBuilder(e.Args)
            .ConfigureServices(services =>
            {
                services.AddSingleton<INavigationViewPageProvider, PageProvider>();

                // Core services
                services.AddSingleton<ISystemInfoService, SystemInfoService>();
                services.AddSingleton<IHardwareMonitorService, HardwareMonitorService>();
                services.AddSingleton<IJunkScanner>(_ => new JunkScanner());
                services.AddSingleton<IStartupManager>(_ => new StartupManager());
                services.AddSingleton<IInstalledAppsService, InstalledAppsService>();
                services.AddSingleton<IFolderScanner>(_ => new FolderScanner());
                services.AddSingleton<IDriveHealthService, DriveHealthService>();
                services.AddSingleton<IBatteryService, BatteryService>();
                services.AddSingleton<IProcessService, ProcessService>();
                services.AddSingleton<IRestorePointService, RestorePointService>();
                services.AddSingleton<IDriverService, DriverService>();
                services.AddSingleton<IAppUpdater, WingetAppUpdater>();
                services.AddSingleton<SentinelSources>();
                services.AddSingleton(sp => new SentinelEngine(sp.GetRequiredService<SentinelSources>().CollectAll, () => Elevation.IsElevated,
                    // Test copies keep their data next to their test settings, never in the real profile.
                    Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir ? System.IO.Path.Combine(dir, "sentinel") : null));
                services.AddSingleton<SentinelWatcher>();
                services.AddSingleton(_ => new TimelineStore(
                    Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } tdir ? System.IO.Path.Combine(tdir, "timeline") : null));
                services.AddSingleton<TimelineRecorder>();
                services.AddSingleton<EnergyRecorder>();
                services.AddSingleton<PowerViewModel>();
                services.AddSingleton<PowerPage>();
                services.AddSingleton(_ => new PcWorkbench.Core.Games.GameReportStore(System.IO.Path.Combine(
                    Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } gdir
                        ? gdir : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench"),
                    "games.json")));
                services.AddSingleton<GameWatcher>();
                services.AddSingleton<GamesViewModel>();
                services.AddSingleton<GamesPage>();
                services.AddSingleton(_ => new ThermalHistoryStore(
                    Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } thdir ? System.IO.Path.Combine(thdir, "thermal-history.jsonl") : null));
                services.AddSingleton<CoolingWatcher>();
                services.AddSingleton<CoolingViewModel>();
                services.AddSingleton<PrivacyViewModel>();
                services.AddSingleton<ConnectionService>();
                services.AddSingleton<ConnectionsViewModel>();
                services.AddSingleton<CrashService>();
                services.AddSingleton<CrashWatcher>();
                services.AddSingleton<UpdateService>();
                services.AddSingleton<BootService>();
                services.AddSingleton<LowSpaceWatcher>();
                services.AddSingleton<WeeklyService>();
                services.AddSingleton<HealthCheckService>();
                services.AddSingleton<HealthCheckViewModel>();
                services.AddSingleton<TrayMemory>();
                services.AddSingleton<AskService>();
                services.AddSingleton<AskViewModel>();
                services.AddSingleton<AskPage>();
                services.AddSingleton<RemoteServer>();
                services.AddSingleton<RemoteViewModel>();
                services.AddSingleton<RemotePage>();
                services.AddSingleton<CrashesViewModel>();
                services.AddSingleton<CrashesPage>();
                services.AddSingleton<PrivacyPage>();
                services.AddSingleton<ConnectionsPage>();
                // PCWORKBENCH_MENU_SAMPLES=1 (testing only): made-up right-click entries and the menu style under a scratch key.
                bool menuSamples = Environment.GetEnvironmentVariable("PCWORKBENCH_MENU_SAMPLES") == "1";
                const string menuKey = @"Software\PcWorkbenchTests\Menu";
                services.AddSingleton(_ => menuSamples
                    ? new TweakEngine(System.IO.Path.Combine(BackupViewModel.Places.DataFolder, "tweaks-backup.json"), (_, path) => (Microsoft.Win32.Registry.CurrentUser, menuKey + @"\Tweaks\" + path))
                    : new TweakEngine());
                services.AddSingleton(_ => new SelfInstaller());
                services.AddSingleton<InstallViewModel>();
                services.AddSingleton<UpdatesViewModel>();
                services.AddSingleton<QuickActionsViewModel>();
                services.AddSingleton<RepairViewModel>();
                services.AddSingleton<TweaksViewModel>();
                services.AddSingleton<TweaksPage>();
                services.AddSingleton<MouseService>();
                services.AddSingleton<MousePage>();
                services.AddSingleton<TimelineViewModel>();
                services.AddSingleton<TimelinePage>();
                services.AddSingleton<SentinelViewModel>();
                services.AddSingleton<SentinelPage>();
                services.AddSingleton<IServicesManager>(_ => new ServicesManager());
                services.AddSingleton<INetworkService, NetworkService>();
                services.AddSingleton<IAppIndex, AppIndex>();
                services.AddSingleton<HotkeyService>();
                services.AddSingleton<CommandBarViewModel>();
                services.AddSingleton<CommandBarWindow>();
                services.AddSingleton<IWifiService, WifiService>();
                services.AddSingleton(_ => new ExplorerMenu());
                services.AddSingleton(_ => menuSamples ? new ContextMenuManager(menuKey + @"\User", menuKey + @"\Machine", menuKey + @"\Blocked") : new ContextMenuManager());
                services.AddSingleton<ISettingsStore>(_ => new SettingsStore());
                services.AddSingleton<IAutoStart>(_ => new AutoStart());

                // Tray + alerts (live for the whole app, window or not)
                services.AddSingleton<TrayService>();
                services.AddSingleton<AlertService>();

                // Shell
                services.AddSingleton<MainWindowViewModel>();
                services.AddSingleton<MainWindow>();

                // Pages (singletons so each page keeps its state while you move around)
                services.AddSingleton<DashboardViewModel>();
                services.AddSingleton<DashboardPage>();
                services.AddSingleton<MonitorViewModel>();
                services.AddSingleton<MonitorPage>();
                services.AddSingleton<CleanerViewModel>();
                services.AddSingleton<CleanerPage>();
                services.AddSingleton(_ => new StartupRemover(
                    Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } sdir ? System.IO.Path.Combine(sdir, "StartupBackups") : null));
                services.AddSingleton<StartupViewModel>();
                services.AddSingleton<StartupPage>();
                services.AddSingleton<AppsViewModel>();
                services.AddSingleton<AppsPage>();
                services.AddSingleton(sp =>
                {
                    // Test copies: made-up apps that can be "removed" safely, and their own memory of what was removed.
                    string? samples = Environment.GetEnvironmentVariable("PCWORKBENCH_BLOAT_SAMPLES");
                    PcWorkbench.Core.Bloatware.IStoreApps store = samples is { Length: > 0 }
                        ? new PcWorkbench.Core.Bloatware.SampleStoreApps(samples) : new PcWorkbench.Core.Bloatware.WindowsStoreApps();
                    var removed = new PcWorkbench.Core.Bloatware.RemovedAppsStore(
                        Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } bdir ? System.IO.Path.Combine(bdir, "bloatware-removed.json") : null);
                    return new PcWorkbench.Core.Bloatware.BloatwareService(store, sp.GetRequiredService<IInstalledAppsService>().GetApps, removed);
                });
                services.AddSingleton<BloatwareWatcher>();
                services.AddSingleton<BloatwareViewModel>();
                services.AddSingleton<BloatwarePage>();
                services.AddSingleton<DiskUsageViewModel>();
                services.AddSingleton<DiskUsagePage>();
                services.AddSingleton<DriveHealthViewModel>();
                services.AddSingleton<DriveHealthPage>();
                services.AddSingleton<BatteryViewModel>();
                services.AddSingleton<BatteryPage>();
                services.AddSingleton<ProcessesViewModel>();
                services.AddSingleton<ProcessesPage>();
                services.AddSingleton<UnlockerViewModel>();
                services.AddSingleton<UnlockerPage>();
                services.AddSingleton<ContextMenuViewModel>();
                services.AddSingleton<ContextMenuPage>();
                services.AddSingleton<RegistryCleanerViewModel>();
                services.AddSingleton<RegistryCleanerPage>();
                services.AddSingleton<NetworkViewModel>();
                services.AddSingleton<NetworkPage>();
                services.AddSingleton<ServicesViewModel>();
                services.AddSingleton<ServicesPage>();
                services.AddSingleton<DriversViewModel>();
                services.AddSingleton<DriversPage>();
                services.AddSingleton<AppUpdatesViewModel>();
                services.AddSingleton<AppUpdatesPage>();
                services.AddSingleton<BackupViewModel>();
                services.AddSingleton<SettingsViewModel>();
                services.AddSingleton<SettingsPage>();
            })
            .Build();

        await _host.StartAsync();

        var tray = _host.Services.GetRequiredService<TrayService>();
        tray.OpenRequested += (_, _) => ShowMainWindow(null);
        tray.OpenMonitorRequested += (_, _) => ShowMainWindow(typeof(MonitorPage));
        tray.OpenSettingsRequested += (_, _) => ShowMainWindow(typeof(SettingsPage));
        tray.ExitRequested += (_, _) => ExitApp();
        tray.CommandBarRequested += (_, _) => ShowCommandBar(null);

        // Command bar: global shortcut from settings; re-registered when the setting changes.
        var settingsStore = _host.Services.GetRequiredService<ISettingsStore>();
        ApplyCommandBarHotkey(settingsStore.Current.CommandBarHotkey);
        settingsStore.Changed += (_, s) =>
        {
            if (s.CommandBarHotkey != (CommandBarHotkeyActive ?? "Off")) Dispatcher.Invoke(() => ApplyCommandBarHotkey(s.CommandBarHotkey));
        };
        _host.Services.GetRequiredService<HotkeyService>().Pressed += (_, _) => _host.Services.GetRequiredService<CommandBarWindow>().Toggle();
        _host.Services.GetRequiredService<IAppIndex>().RefreshInBackground();

        var alerts = _host.Services.GetRequiredService<AlertService>();
        alerts.ShowMonitorRequested += (_, _) => ShowMainWindow(typeof(MonitorPage));
        alerts.Start();

        var sentinel = _host.Services.GetRequiredService<SentinelWatcher>();
        sentinel.ShowRequested += (_, _) => ShowMainWindow(typeof(SentinelPage));
        sentinel.Start();

        _host.Services.GetRequiredService<EnergyRecorder>().Start();
        _host.Services.GetRequiredService<TimelineRecorder>().Start();
        var cooling = _host.Services.GetRequiredService<CoolingWatcher>();
        cooling.ShowRequested += (_, _) => ShowMainWindow(typeof(MonitorPage));
        cooling.Start();
        var games = _host.Services.GetRequiredService<GameWatcher>();
        games.ShowRequested += (_, id) =>
        {
            _host.Services.GetRequiredService<GamesViewModel>().Select(id);
            ShowMainWindow(typeof(GamesPage));
        };
        games.Start();
        _host.Services.GetRequiredService<RemoteServer>().StartIfEnabled();
        var crashWatcher = _host.Services.GetRequiredService<CrashWatcher>();
        crashWatcher.ShowRequested += (_, _) => ShowMainWindow(typeof(CrashesPage));
        crashWatcher.Start();
        var updates = _host.Services.GetRequiredService<UpdateService>();
        updates.ShowRequested += (_, _) => ShowMainWindow(typeof(SettingsPage));
        updates.Start();
        var space = _host.Services.GetRequiredService<LowSpaceWatcher>();
        space.ShowRequested += (_, drive) =>
        {
            ShowMainWindow(typeof(DiskUsagePage));
            _ = _host.Services.GetRequiredService<DiskUsageViewModel>().ScanPathAsync(drive);
        };
        space.Start();
        var boot = _host.Services.GetRequiredService<BootService>();
        boot.ShowRequested += (_, _) => ShowMainWindow(typeof(StartupPage));
        boot.Start();
        var weekly = _host.Services.GetRequiredService<WeeklyService>();
        weekly.ShowRequested += async (_, week) =>
        {
            ShowMainWindow(typeof(DashboardPage));
            await _host.Services.GetRequiredService<DashboardViewModel>().LoadWeekAsync(week);
        };
        weekly.Start();
        var bloatware = _host.Services.GetRequiredService<BloatwareWatcher>();
        bloatware.ShowRequested += (_, _) =>
        {
            ShowMainWindow(typeof(BloatwarePage));
            var refresh = _host.Services.GetRequiredService<BloatwareViewModel>().RefreshCommand;
            if (refresh.CanExecute(null)) refresh.Execute(null);
        };
        bloatware.Start();
        _host.Services.GetRequiredService<MouseService>().Start();

        var window = _host.Services.GetRequiredService<MainWindow>();
        window.Closing += OnMainWindowClosing;
        MainWindow = window;
        if (!startInTray) window.Show();
        _host.Services.GetRequiredService<TrayMemory>().Watch(window);

        InstanceChannel.Listen(args => Dispatcher.InvokeAsync(() => HandleCommand(args, fromAnotherLaunch: true)), _stopChannel.Token);
        HandleCommand(e.Args, fromAnotherLaunch: false);
    }

    private static string QuoteArg(string a) => a.Contains(' ') || a.Contains('"') || a.Length == 0 ? "\"" + a.Replace("\"", "\\\"") + "\"" : a;

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>Why the command bar shortcut couldn't be registered, or null.</summary>
    public string? CommandBarHotkeyProblem { get; private set; }
    public string? CommandBarHotkeyActive => _host?.Services.GetRequiredService<HotkeyService>().Active;
    public event EventHandler? CommandBarHotkeyChanged;

    private void ApplyCommandBarHotkey(string spec)
    {
        if (_host is null) return;
        CommandBarHotkeyProblem = _host.Services.GetRequiredService<HotkeyService>().Register(spec);
        _host.Services.GetRequiredService<TrayService>().SetCommandBarHotkey(CommandBarHotkeyActive);
        CommandBarHotkeyChanged?.Invoke(this, EventArgs.Empty);
        _host.Services.GetRequiredService<SettingsViewModel>().RefreshCommandBarNote();
    }

    public void ShowCommandBar(string? query)
    {
        if (_host is null || _exiting) return;
        _host.Services.GetRequiredService<CommandBarWindow>().ShowBar(query);
    }

    /// <summary>Acts on --unlock PATH, --disk PATH, --command TEXT or --page NAME, from our own command line or from a later launch.</summary>
    private async void HandleCommand(string[] args, bool fromAnotherLaunch)
    {
        if (_host is null) return;
        if (args.Contains("--uninstall", StringComparer.OrdinalIgnoreCase))
        {
            if (!args.Contains("--quiet", StringComparer.OrdinalIgnoreCase)) ShowMainWindow(typeof(SettingsPage));
            await _host.Services.GetRequiredService<InstallViewModel>().UninstallAsync(args.Contains("--quiet", StringComparer.OrdinalIgnoreCase));
            return;
        }
        if (ArgValue(args, "--command") is { } command || args.Contains("--command", StringComparer.OrdinalIgnoreCase))
        {
            ShowCommandBar(ArgValue(args, "--command"));
        }
        else if (ArgValue(args, "--unlock") is { } unlock)
        {
            ShowMainWindow(typeof(UnlockerPage));
            await _host.Services.GetRequiredService<UnlockerViewModel>().CheckPathAsync(unlock);
        }
        else if (ArgValue(args, "--disk") is { } disk)
        {
            ShowMainWindow(typeof(DiskUsagePage));
            await _host.Services.GetRequiredService<DiskUsageViewModel>().ScanPathAsync(disk);
        }
        else if (fromAnotherLaunch)
        {
            ShowMainWindow(ArgValue(args, "--page") is { } page ? MainWindow_PageType(page) : null);
        }
    }

    private static Type? MainWindow_PageType(string name) => Views.MainWindow.PageType(name);

    /// <summary>
    /// Only one copy runs (it owns the tray icon and the sensors). A later launch passes its arguments to that copy
    /// (e.g. a right-click "Unlock with PcWorkbench") and exits.
    /// </summary>
    private bool TryBecomeOnlyInstance(string[] args, bool quiet)
    {
        bool restarted = args.Contains(RestartedArg, StringComparer.OrdinalIgnoreCase);
        bool otherRunning;
        try
        {
            _instanceMutex = new Mutex(true, MutexName, out bool createdNew);
            if (createdNew) return true;
            bool acquired = false;
            // After "Restart as administrator" the old copy needs a moment to close.
            try { acquired = _instanceMutex.WaitOne(restarted ? TimeSpan.FromSeconds(10) : TimeSpan.Zero); }
            catch (AbandonedMutexException) { acquired = true; } // previous copy crashed: we own it now
            if (acquired) return true;
            _instanceMutex.Dispose();
            _instanceMutex = null;
            otherRunning = true;
        }
        catch (UnauthorizedAccessException)
        {
            otherRunning = true; // the running copy is elevated, so we can't even open its mutex
        }

        if (otherRunning && !quiet && !InstanceChannel.TrySend(args.Where(a => !a.Equals(RestartedArg, StringComparison.OrdinalIgnoreCase)).ToArray()))
            MessageBox.Show("PcWorkbench is already running but didn't respond. Open it from its icon in the notification area.",
                "PcWorkbench", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    private void ReleaseInstance()
    {
        if (_instanceMutex is null) return;
        try { _instanceMutex.ReleaseMutex(); } catch (ApplicationException) { }
        _instanceMutex.Dispose();
        _instanceMutex = null;
    }

    public void ShowMainWindow(Type? page)
    {
        if (_host is null || _exiting) return;
        var window = _host.Services.GetRequiredService<MainWindow>();
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (Environment.GetEnvironmentVariable("PCWORKBENCH_NO_ACTIVATE") != "1") window.Activate(); // automated checks stay in the background
        if (page is not null) window.ShowPage(page);
    }

    private void OnMainWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_exiting || _host is null) return;
        var settings = _host.Services.GetRequiredService<ISettingsStore>();
        if (!settings.Current.MinimizeToTrayOnClose)
        {
            ExitApp();
            return;
        }

        e.Cancel = true;
        ((Window)sender!).Hide();
        if (!settings.Current.TrayHintShown)
        {
            settings.Update(s => s.TrayHintShown = true);
            _host.Services.GetRequiredService<TrayService>().Notify("PcWorkbench is still running",
                "It keeps watching temperatures from the notification area. Right-click the icon and choose Exit to close it completely.",
                warning: false);
        }
    }

    /// <summary>Really quits: removes the tray icon, stops sensors, closes the window.</summary>
    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        Shutdown();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        if (_host is not null)
        {
            _host.Services.GetService<AlertService>()?.Dispose();
            _host.Services.GetService<TrayService>()?.Dispose();
            _host.Services.GetService<HotkeyService>()?.Dispose();
            _host.Services.GetService<SentinelWatcher>()?.Dispose();
            _host.Services.GetService<GameWatcher>()?.Dispose();
            _host.Services.GetService<EnergyRecorder>()?.Dispose();
            _host.Services.GetService<TimelineRecorder>()?.Dispose();
            _host.Services.GetService<CoolingWatcher>()?.Dispose();
            _host.Services.GetService<CrashWatcher>()?.Dispose();
            _host.Services.GetService<UpdateService>()?.Dispose();
            _host.Services.GetService<BootService>()?.Dispose();
            _host.Services.GetService<LowSpaceWatcher>()?.Dispose();
            _host.Services.GetService<WeeklyService>()?.Dispose();
            _host.Services.GetService<TrayMemory>()?.Dispose();
            _host.Services.GetService<ConnectionService>()?.Dispose();
            _host.Services.GetService<AskService>()?.Dispose();
            _host.Services.GetService<RemoteServer>()?.Dispose();
            _host.Services.GetService<MouseService>()?.Dispose();
            await _host.StopAsync(TimeSpan.FromSeconds(2));
            _host.Dispose();
        }
        _stopChannel.Cancel();
        ReleaseInstance();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _host?.Services.GetService<ILogger<App>>()?.LogError(e.Exception, "Unhandled UI exception");
        MessageBox.Show(e.Exception.Message, "PcWorkbench error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
