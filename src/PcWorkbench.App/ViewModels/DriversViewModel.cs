using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Drivers;
using PcWorkbench.Core.Recovery;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class DriverUpdateItem(DriverUpdate update) : ObservableObject
{
    public DriverUpdate Update { get; } = update;
    public string Title => Update.Title;
    public string Details => string.Join("  ·  ", new[]
    {
        Update.Class, Update.Manufacturer, Update.Date?.ToString("d MMM yyyy"),
        Update.SizeBytes is > 0 ? ByteSize.Format(Update.SizeBytes.Value) : null,
        Update.NeedsEula ? "Has a licence: install from Windows Update settings" : null,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    [ObservableProperty] private bool _isSelected = !update.NeedsEula;
}

public sealed class DriverItem(InstalledDriver d)
{
    public InstalledDriver Driver { get; } = d;
    public string Device => Driver.Device;
    public string Details => string.Join("  ·  ", new[] { Driver.Class is { } c ? Pretty(c) : null, Driver.Provider, Driver.Version is { } v ? "v" + v : null, Driver.IsSigned ? null : "Unsigned" }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string DateText => Driver.Date?.ToString("d MMM yyyy") ?? "";
    public string AgeText => Driver.Date is { } date ? Age(date) : "";
    public DateTime DateSort => Driver.Date ?? DateTime.MinValue;

    private static string Age(DateTime d)
    {
        double years = (DateTime.Today - d).TotalDays / 365.25;
        return years < 1 ? "this year" : years < 2 ? "1 year old" : $"{(int)years} years old";
    }

    private static string Pretty(string cls) => cls.ToUpperInvariant() switch
    {
        "SOFTWARECOMPONENT" => "Software component",
        "MEDIA" => "Sound / media",
        "NET" => "Network",
        "DISPLAY" => "Graphics",
        "SYSTEM" => "System",
        "HIDCLASS" => "Input",
        "USB" => "USB",
        "BLUETOOTH" => "Bluetooth",
        _ => cls.Length > 1 ? char.ToUpperInvariant(cls[0]) + cls[1..].ToLowerInvariant() : cls,
    };
}

public partial class DriversViewModel : ObservableObject
{
    private readonly IDriverService _service;
    private readonly IRestorePointService _restore;
    private bool _loaded;

    public DriversViewModel(IDriverService service, IRestorePointService restore)
    {
        _service = service;
        _restore = restore;
        View = CollectionViewSource.GetDefaultView(Drivers);
        View.Filter = o => o is DriverItem d && (ShowMicrosoft || d.Driver.IsThirdParty)
            && (string.IsNullOrWhiteSpace(Search) || d.Device.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || (d.Driver.Provider?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false));
        View.SortDescriptions.Add(new SortDescription(nameof(DriverItem.DateSort), ListSortDirection.Ascending));
    }

    public ObservableCollection<DriverUpdateItem> Updates { get; } = [];
    public ObservableCollection<DriverItem> Drivers { get; } = [];
    public ICollectionView View { get; }
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _showMicrosoft;
    [ObservableProperty] private string _driversSummary = "Loading…";
    [ObservableProperty] private string _updatesSummary = "Ask Windows Update whether newer drivers are available for your hardware.";
    [ObservableProperty] private bool _hasSearched;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(InstallCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    partial void OnSearchChanged(string value) => View.Refresh();
    partial void OnShowMicrosoftChanged(bool value) => View.Refresh();

    public async Task ActivateAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await LoadDriversAsync();
    }

    private async Task LoadDriversAsync()
    {
        var list = await Task.Run(_service.GetInstalled);
        Drivers.Clear();
        foreach (var d in list) Drivers.Add(new DriverItem(d));
        int third = list.Count(d => d.IsThirdParty);
        DriversSummary = $"{list.Count} drivers, {third} from hardware makers (shown, oldest first) and {list.Count - third} built into Windows.";
    }

    private bool NotBusy() => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task CheckAsync()
    {
        IsBusy = true;
        BusyText = "Checking Windows Update… (up to a minute)";
        ShowMessage = false;
        try
        {
            var updates = await Task.Run(_service.SearchUpdates);
            Updates.Clear();
            foreach (var u in updates.OrderBy(u => u.Title)) Updates.Add(new DriverUpdateItem(u));
            UpdatesSummary = updates.Count == 0
                ? "Windows Update has no newer drivers for this PC right now."
                : $"Windows Update offers {updates.Count} driver update{(updates.Count == 1 ? "" : "s")} for this PC." +
                  (IsElevated ? " Tick the ones you want, then Install." : " Restart as administrator to install them.");
            HasSearched = true;
        }
        catch (InvalidOperationException e)
        {
            Show(InfoBarSeverity.Error, "Couldn't check Windows Update", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task InstallAsync()
    {
        var chosen = Updates.Where(u => u.IsSelected).ToList();
        if (chosen.Count == 0)
        {
            Show(InfoBarSeverity.Informational, "Nothing selected", "Tick at least one driver update.");
            return;
        }
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Install {chosen.Count} driver update{(chosen.Count == 1 ? "" : "s")}?",
            Content = string.Join("\n", chosen.Select(c => "•  " + c.Title)) +
                      "\n\nA restore point is created first. Devices may flicker or briefly disconnect while installing, and a restart may be needed.",
            PrimaryButtonText = "Install",
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        IsBusy = true;
        try
        {
            BusyText = "Creating a restore point…";
            var rp = await Task.Run(() => _restore.Create("PcWorkbench: before driver updates"));
            if (!rp.IsCovered)
            {
                IsBusy = false;
                var ask = new Wpf.Ui.Controls.MessageBox
                {
                    Title = "No restore point",
                    Content = rp.Message + "\n\nInstall the drivers anyway?",
                    PrimaryButtonText = "Install anyway",
                    CloseButtonText = "Cancel",
                };
                if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
                IsBusy = true;
            }

            var progress = new Progress<string>(t => BusyText = t);
            var summary = await Task.Run(() => _service.Install(chosen.Select(c => c.Update.Id).ToList(), progress));
            int ok = summary.Results.Count(r => r.Status == DriverInstallStatus.Installed);
            var problems = summary.Results.Where(r => r.Status != DriverInstallStatus.Installed).ToList();
            Show(problems.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                $"Installed {ok} of {summary.Results.Count} driver update{(summary.Results.Count == 1 ? "" : "s")}",
                (summary.RebootRequired ? "Restart your PC to finish. " : "") +
                string.Join(" ", problems.Select(p => $"{p.Title}: {p.Error}")));
        }
        catch (UnauthorizedAccessException e)
        {
            Show(InfoBarSeverity.Error, "Couldn't install", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
        await LoadDriversAsync();
        await CheckAsync();
        ShowMessage = true;
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
