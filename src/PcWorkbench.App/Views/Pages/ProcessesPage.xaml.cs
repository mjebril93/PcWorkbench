using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class ProcessesPage : Page
{
    public ProcessesPage(ProcessesViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += async (_, _) => await viewModel.ActivateAsync();
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
