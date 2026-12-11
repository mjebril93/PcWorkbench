using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class ConnectionsPage : Page
{
    public ConnectionsPage(ConnectionsViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.Activate();
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
