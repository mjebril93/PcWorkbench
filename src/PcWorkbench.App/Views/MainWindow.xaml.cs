using PcWorkbench.App.ViewModels;
using PcWorkbench.App.Views.Pages;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.Views;

public partial class MainWindow : FluentWindow
{
    public MainWindow(MainWindowViewModel viewModel, INavigationViewPageProvider pageProvider)
    {
        DataContext = viewModel;
        SystemThemeWatcher.Watch(this);
        InitializeComponent();

        RootNavigation.SetPageProviderService(pageProvider);
        Loaded += (_, _) => RootNavigation.Navigate(StartPage());
    }

    public void ShowPage(Type page) => RootNavigation.Navigate(page);

    /// <summary>"--page Startup" opens StartupPage first (handy for shortcuts). Defaults to the Dashboard.</summary>
    private static Type StartPage()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.FindIndex(args, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length) return typeof(DashboardPage);
        string name = args[i + 1].EndsWith("Page", StringComparison.OrdinalIgnoreCase) ? args[i + 1] : args[i + 1] + "Page";
        return typeof(DashboardPage).Assembly.GetTypes()
            .FirstOrDefault(t => t.Namespace == typeof(DashboardPage).Namespace && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? typeof(DashboardPage);
    }
}
