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
        Loaded += (_, _) =>
        {
            MakeMenuScrollable();
            RootNavigation.Navigate(StartPage());
        };
    }

    public void ShowPage(Type page) => RootNavigation.Navigate(page);

    /// <summary>"--page Startup" opens StartupPage first (handy for shortcuts). Defaults to the Dashboard.</summary>
    private static Type StartPage()
    {
        string[] args = Environment.GetCommandLineArgs();
        int i = Array.FindIndex(args, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
        return i < 0 || i + 1 >= args.Length ? typeof(DashboardPage) : PageType(args[i + 1]) ?? typeof(DashboardPage);
    }

    /// <summary>
    /// WPF-UI's left menu doesn't scroll, so on short screens (laptops, or with the admin banner showing) the last
    /// pages end up hidden behind the Settings footer. Give the menu list a vertical scroller.
    /// </summary>
    private void MakeMenuScrollable()
    {
        if (RootNavigation.Template?.FindName("PART_MenuItemsItemsControl", RootNavigation) is not System.Windows.Controls.ItemsControl menu) return;
        var scroller = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.ScrollViewer));
        scroller.SetValue(System.Windows.Controls.ScrollViewer.VerticalScrollBarVisibilityProperty, System.Windows.Controls.ScrollBarVisibility.Auto);
        scroller.SetValue(System.Windows.Controls.ScrollViewer.HorizontalScrollBarVisibilityProperty, System.Windows.Controls.ScrollBarVisibility.Disabled);
        scroller.AppendChild(new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.ItemsPresenter)));
        menu.Template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.ItemsControl)) { VisualTree = scroller };

        // The pane gives the list unlimited height, so cap it at the space above the footer.
        if (RootNavigation.Template.FindName("PART_FooterMenuItemsItemsControl", RootNavigation) is not System.Windows.FrameworkElement footer) return;
        void Fit()
        {
            if (!menu.IsVisible || !footer.IsVisible) return;
            double top = menu.TranslatePoint(new System.Windows.Point(), this).Y;
            double bottom = footer.TranslatePoint(new System.Windows.Point(), this).Y;
            double available = bottom - top - 8;
            if (available > 100 && Math.Abs(menu.MaxHeight - available) > 1) menu.MaxHeight = available;
        }
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded);
        footer.SizeChanged += (_, _) => Fit();
        menu.LayoutUpdated += (_, _) => Fit();
        Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public static Type? PageType(string name)
    {
        if (!name.EndsWith("Page", StringComparison.OrdinalIgnoreCase)) name += "Page";
        return typeof(DashboardPage).Assembly.GetTypes()
            .FirstOrDefault(t => t.Namespace == typeof(DashboardPage).Namespace && t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
