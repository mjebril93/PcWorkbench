using System.Windows;
using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class UnlockerPage : Page
{
    public UnlockerPage(UnlockerViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
                await viewModel.CheckPathAsync(paths[0]);
        };
    }
}
