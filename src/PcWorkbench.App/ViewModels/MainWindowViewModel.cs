using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    // Hidden until we know there's a battery (the WMI check runs in the background at startup).
    [ObservableProperty] private Visibility _batteryVisibility = Visibility.Collapsed;

    public MainWindowViewModel(IBatteryService battery)
    {
        _ = Task.Run(() => battery.HasBattery).ContinueWith(
            t => { if (t.Result) BatteryVisibility = Visibility.Visible; },
            TaskScheduler.FromCurrentSynchronizationContext());
    }

    public bool IsElevated { get; } = Elevation.IsElevated;

    public bool ShowElevationWarning => !IsElevated;

    public string Title => IsElevated ? "PcWorkbench (Administrator)" : "PcWorkbench";

    [RelayCommand]
    private void RestartElevated()
    {
        if (Elevation.TryRestartElevated(App.RestartedArg))
            ((App)Application.Current).ExitApp();
    }
}
