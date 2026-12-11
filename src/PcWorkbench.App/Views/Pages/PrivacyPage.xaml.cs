using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class PrivacyPage : Page
{
    public PrivacyPage(PrivacyViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.Activate();
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
