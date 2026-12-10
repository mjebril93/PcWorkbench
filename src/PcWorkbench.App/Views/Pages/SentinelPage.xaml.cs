using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class SentinelPage : Page
{
    public SentinelPage(SentinelViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += async (_, _) => await viewModel.ActivateAsync();
    }
}
