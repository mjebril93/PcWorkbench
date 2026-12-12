using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class RemotePage : Page
{
    public RemotePage(RemoteViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.Activate();
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
