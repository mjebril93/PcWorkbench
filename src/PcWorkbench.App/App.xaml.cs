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
using PcWorkbench.Core.Startup;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Abstractions;

namespace PcWorkbench.App;

public partial class App : Application
{
    private IHost? _host;

    public static IServiceProvider Services => ((App)Current)._host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
            })
            .Build();

        await _host.StartAsync();
        _host.Services.GetRequiredService<MainWindow>().Show();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(2));
            _host.Dispose();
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
