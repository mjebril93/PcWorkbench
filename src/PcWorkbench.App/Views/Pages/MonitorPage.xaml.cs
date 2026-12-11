using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class MonitorPage : Page
{
    public MonitorPage(MonitorViewModel viewModel, CoolingViewModel cooling)
    {
        DataContext = viewModel;
        InitializeComponent();
        CoolingPanel.DataContext = cooling;
        Loaded += (_, _) =>
        {
            viewModel.Activate();
            _ = cooling.RefreshAsync();
        };
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
