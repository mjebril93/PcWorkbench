using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class DashboardPage : Page
{
    public DashboardPage(DashboardViewModel viewModel, QuickActionsViewModel quickActions)
    {
        DataContext = viewModel;
        InitializeComponent();
        QuickActionsPanel.DataContext = quickActions;
        Loaded += async (_, _) =>
        {
            _ = quickActions.RefreshAsync();
            await viewModel.ActivateAsync();
        };
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
