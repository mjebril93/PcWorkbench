using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class DashboardPage : Page
{
    public DashboardPage(DashboardViewModel viewModel, QuickActionsViewModel quickActions, RepairViewModel repair, HealthCheckViewModel health)
    {
        DataContext = viewModel;
        InitializeComponent();
        QuickActionsPanel.DataContext = quickActions;
        RepairPanel.DataContext = repair;
        HealthPanel.DataContext = health;
        Loaded += async (_, _) =>
        {
            _ = quickActions.RefreshAsync();
            await viewModel.ActivateAsync();
        };
        Unloaded += (_, _) => viewModel.Deactivate();
    }

    // Keep the newest output line in view while a tool runs.
    private void RepairOutput_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();
}
