using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Startup;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class StartupItem : ObservableObject
{
    private readonly Func<StartupItem, bool, Task<bool>> _toggle;
    private bool _suppress;

    public StartupItem(StartupEntry entry, bool canToggle, Func<StartupItem, bool, Task<bool>> toggle)
    {
        Entry = entry;
        CanToggle = canToggle;
        _toggle = toggle;
        _isEnabled = entry.IsEnabled;
    }

    public StartupEntry Entry { get; private set; }
    public string Name => Entry.Name;
    public string Publisher => Entry.ExecutablePath is null ? "File not found: probably left over from an uninstalled app"
        : Entry.Publisher ?? "Unknown publisher";
    public bool IsMissing => Entry.ExecutablePath is null;
    public string Command => Entry.Command;
    public string SourceLabel => Entry.SourceLabel;
    public bool CanToggle { get; }
    public bool HasFile => Entry.ExecutablePath is not null;
    public string ToggleToolTip => CanToggle ? "Run at sign-in" : "Restart as administrator to change this entry";

    [ObservableProperty] private ImageSource? _icon;
    [ObservableProperty] private bool _isEnabled;
    [ObservableProperty] private bool _isBusy;

    async partial void OnIsEnabledChanged(bool value)
    {
        if (_suppress) return;
        IsBusy = true;
        bool ok = await _toggle(this, value);
        IsBusy = false;
        if (ok)
        {
            Entry = Entry with { IsEnabled = value };
        }
        else
        {
            _suppress = true;
            IsEnabled = !value; // put the switch back
            _suppress = false;
        }
    }
}

public partial class StartupViewModel : ObservableObject
{
    private readonly IStartupManager _manager;
    private bool _loaded;

    public ObservableCollection<StartupItem> Items { get; } = [];
    public ICollectionView View { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isLoading;

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _search = "";

    [ObservableProperty] private bool _showError;
    [ObservableProperty] private string _errorMessage = "";

    public bool ShowAdminNote { get; } = !Elevation.IsElevated;

    public StartupViewModel(IStartupManager manager)
    {
        _manager = manager;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is StartupItem i && Matches(i);
        View.SortDescriptions.Add(new SortDescription(nameof(StartupItem.Name), ListSortDirection.Ascending));
    }

    partial void OnSearchChanged(string value) => View.Refresh();

    public async Task ActivateAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    private bool CanRefresh() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        ShowError = false;
        try
        {
            var entries = await Task.Run(_manager.GetEntries);
            bool elevated = Elevation.IsElevated;
            Items.Clear();
            foreach (var e in entries)
                Items.Add(new StartupItem(e, elevated || !e.RequiresAdmin, ToggleAsync) { Icon = FileIcons.Get(e.ExecutablePath) });
            UpdateSummary();
        }
        catch (Exception e)
        {
            ErrorMessage = e.Message;
            ShowError = true;
        }
        finally
        {
            IsLoading = false;
        }
    }

    [RelayCommand]
    private static void OpenLocation(StartupItem item)
    {
        if (item.Entry.ExecutablePath is { } path)
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private async Task<bool> ToggleAsync(StartupItem item, bool enabled)
    {
        try
        {
            ShowError = false;
            await Task.Run(() => _manager.SetEnabled(item.Entry, enabled));
            UpdateSummary();
            return true;
        }
        catch (Exception e)
        {
            ErrorMessage = $"Couldn't {(enabled ? "enable" : "disable")} {item.Name}: {e.Message}";
            ShowError = true;
            return false;
        }
    }

    private void UpdateSummary()
    {
        int enabled = Items.Count(i => i.IsEnabled);
        Summary = $"{Items.Count} startup items · {enabled} run when you sign in. Disabling only stops the auto-start; nothing is uninstalled.";
    }

    private bool Matches(StartupItem i) =>
        string.IsNullOrWhiteSpace(Search)
        || i.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || i.Publisher.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || i.Command.Contains(Search, StringComparison.OrdinalIgnoreCase);
}
