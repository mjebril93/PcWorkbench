using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class RegistryCleanerPage : Page
{
    public RegistryCleanerPage(RegistryCleanerViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
