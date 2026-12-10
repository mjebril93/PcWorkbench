using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class DiskUsagePage : Page
{
    public DiskUsagePage(DiskUsageViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
    }
}
