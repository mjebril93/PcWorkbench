using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class AskPage : Page
{
    public AskPage(AskViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            viewModel.Activate();
            if (viewModel.IsReady) QuestionBox.Focus();
        };
        Unloaded += (_, _) => viewModel.Deactivate();
    }
}
