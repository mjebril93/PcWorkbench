using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class SettingsPage : Page
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            viewModel.RefreshAutoStart();
            // Focus lands on the first number box and scrolls the title away; start at the top instead.
            Dispatcher.BeginInvoke(ScrollAllToTop, System.Windows.Threading.DispatcherPriority.ContextIdle);
        };
    }

    private void ScrollAllToTop()
    {
        for (System.Windows.DependencyObject? d = Scroller; d is not null; d = System.Windows.Media.VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer sv) sv.ScrollToTop();
    }
}
