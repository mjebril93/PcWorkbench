using System.Windows.Controls;
using PcWorkbench.App.ViewModels;

namespace PcWorkbench.App.Views.Pages;

public partial class GamesPage : Page
{
    private string? _open;

    public GamesPage(GamesViewModel viewModel)
    {
        DataContext = viewModel;
        InitializeComponent();
        Loaded += (_, _) => viewModel.Activate();
        Unloaded += (_, _) => viewModel.Deactivate();
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GamesViewModel.Open) && viewModel.Open?.Entry.Game.Key != _open)
            {
                _open = viewModel.Open?.Entry.Game.Key;
                Scroller.ScrollToTop();
            }
        };
    }
}
