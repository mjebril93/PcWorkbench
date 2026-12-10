using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class NetworkPage : Page
{
    public NetworkPage(NetworkViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += async (_, _) => await viewModel.ActivateAsync();
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
