using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    public bool IsElevated { get; } = Elevation.IsElevated;

    public bool ShowElevationWarning => !IsElevated;

    public string Title => IsElevated ? "PcWorkbench (Administrator)" : "PcWorkbench";

    [RelayCommand]
    private void RestartElevated()
    {
        if (Elevation.TryRestartElevated())
            Application.Current.Shutdown();
    }
}
