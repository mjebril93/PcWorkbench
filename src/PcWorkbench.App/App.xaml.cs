using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PcWorkbench.App.Services;
using PcWorkbench.App.ViewModels;
using PcWorkbench.App.Views;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Cleaner;
using PcWorkbench.Core.DiskUsage;
using PcWorkbench.Core.Drives;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.Recovery;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Startup;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Abstractions;

namespace PcWorkbench.App;

public partial class App : Application
{
    /// <summary>Passed by "Restart as administrator", so the new copy waits for this one to close.</summary>
    public const string RestartedArg = "--restarted";

    private const string MutexName = "PcWorkbench.SingleInstance";
    private const string ShowEventName = "PcWorkbench.ShowWindow";

    private IHost? _host;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showEvent;
    private bool _exiting;

    public static IServiceProvider Services => ((App)Current)._host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool startInTray = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);

        if (!TryBecomeOnlyInstance(e.Args.Contains(RestartedArg, StringComparer.OrdinalIgnoreCase), startInTray))
        {
            Shutdown();
            return;
        }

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
                services.AddSingleton<StartupViewModel>();
                services.AddSingleton<StartupPage>();
                services.AddSingleton<AppsViewModel>();
                services.AddSingleton<AppsPage>();
                services.AddSingleton<DiskUsageViewModel>();
                services.AddSingleton<DiskUsagePage>();
                services.AddSingleton<DriveHealthViewModel>();
                services.AddSingleton<DriveHealthPage>();
                services.AddSingleton<BatteryViewModel>();
                services.AddSingleton<BatteryPage>();
                services.AddSingleton<ProcessesViewModel>();
                services.AddSingleton<ProcessesPage>();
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

        var alerts = _host.Services.GetRequiredService<AlertService>();
        alerts.ShowMonitorRequested += (_, _) => ShowMainWindow(typeof(MonitorPage));
        alerts.Start();

        var window = _host.Services.GetRequiredService<MainWindow>();
        window.Closing += OnMainWindowClosing;
        MainWindow = window;
        if (!startInTray) window.Show();

        ListenForShowRequests();
    }

    /// <summary>
    /// Only one copy runs (it owns the tray icon and the sensors). A second launch asks the first to show its window.
    /// </summary>
    private bool TryBecomeOnlyInstance(bool restarted, bool quiet)
    {
        try
        {
            _instanceMutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                // After "Restart as administrator" the old copy needs a moment to close.
                bool acquired = false;
                try { acquired = _instanceMutex.WaitOne(restarted ? TimeSpan.FromSeconds(10) : TimeSpan.Zero); }
                catch (AbandonedMutexException) { acquired = true; } // previous copy crashed: we own it now
                if (!acquired)
                {
                    _instanceMutex.Dispose();
                    _instanceMutex = null;
                    if (!quiet) SignalExistingInstance();
                    return false;
                }
            }
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // The running copy is elevated; a normal process may not even open its handles.
            if (!quiet)
                MessageBox.Show("PcWorkbench is already running as administrator. Open it from its icon in the notification area.",
                    "PcWorkbench", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
    }

    private static void SignalExistingInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var ev))
                using (ev) ev.Set();
        }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show("PcWorkbench is already running as administrator. Open it from its icon in the notification area.",
                "PcWorkbench", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ListenForShowRequests()
    {
        var ev = _showEvent!;
        var thread = new Thread(() =>
        {
            try
            {
                while (ev.WaitOne())
                {
                    if (_exiting) return;
                    Dispatcher.InvokeAsync(() => ShowMainWindow(null));
                }
            }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true, Name = "PcWorkbench show-window listener" };
        thread.Start();
    }

    public void ShowMainWindow(Type? page)
    {
        if (_host is null || _exiting) return;
        var window = _host.Services.GetRequiredService<MainWindow>();
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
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
        _showEvent?.Set(); // wake the listener so it can finish
        Shutdown();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        if (_host is not null)
        {
            _host.Services.GetService<AlertService>()?.Dispose();
            _host.Services.GetService<TrayService>()?.Dispose();
            await _host.StopAsync(TimeSpan.FromSeconds(2));
            _host.Dispose();
        }
        _showEvent?.Dispose();
        if (_instanceMutex is not null)
        {
            try { _instanceMutex.ReleaseMutex(); } catch (ApplicationException) { }
            _instanceMutex.Dispose();
        }
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _host?.Services.GetService<ILogger<App>>()?.LogError(e.Exception, "Unhandled UI exception");
        MessageBox.Show(e.Exception.Message, "PcWorkbench error", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
