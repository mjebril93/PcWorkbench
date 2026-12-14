using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.WinServices;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed record ModeOption(StartMode Mode, string Label);

public partial class ServiceItem : ObservableObject
{
    private readonly Func<ServiceItem, StartMode, Task> _onModePicked;
    private bool _suppress;

    public ServiceItem(ServiceInfo info, bool elevated, Func<ServiceItem, StartMode, Task> onModePicked)
    {
        _onModePicked = onModePicked;
        Info = info;
        Elevated = elevated;
        _selectedMode = info.StartMode;
    }

    public ServiceInfo Info { get; private set; }
    public bool Elevated { get; }
    public string DisplayName => Info.DisplayName;
    public string Subtitle => string.Join("  ·  ", new[] { Info.Name, Info.Publisher, Info.IsProtected ? "Core Windows service: locked" : null }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string? Description => Info.Description;
    public string StateText => Info.State switch { "Running" => "Running", "Stopped" => "Stopped", var s => s };
    public bool IsRunning => Info.IsRunning;
    public bool CanChangeMode => Elevated && Info.CanChangeStartMode;
    public bool CanStart => Elevated && Info.IsStopped && Info.StartMode != StartMode.Disabled;
    public bool CanStop => Elevated && Info.IsRunning && !Info.IsProtected;
    public IReadOnlyList<ModeOption> Modes { get; } =
        StartModes.Choosable.Select(m => new ModeOption(m, StartModes.Label(m))).ToList();
    public string ModeText => StartModes.Label(Info.StartMode);

    [ObservableProperty] private StartMode _selectedMode;

    /// <summary>Matches the search and filter. The list re-filters live on this, so typing only adds or removes the rows that changed.</summary>
    [ObservableProperty] private bool _shown = true;

    partial void OnSelectedModeChanged(StartMode value)
    {
        if (_suppress || value == Info.StartMode) return;
        _ = _onModePicked(this, value);
    }

    public void Update(ServiceInfo info)
    {
        Info = info;
        _suppress = true;
        SelectedMode = info.StartMode;
        _suppress = false;
        OnPropertyChanged(string.Empty); // refresh every binding
    }
}

public partial class ServicesViewModel : ObservableObject
{
    private readonly IServicesManager _manager;
    private bool _loaded;

    public ServicesViewModel(IServicesManager manager)
    {
        _manager = manager;
        var view = (ListCollectionView)CollectionViewSource.GetDefaultView(Items);
        view.Filter = o => o is ServiceItem { Shown: true };
        view.IsLiveFiltering = true;
        view.LiveFilteringProperties.Add(nameof(ServiceItem.Shown));
        view.SortDescriptions.Add(new SortDescription(nameof(ServiceItem.DisplayName), ListSortDirection.Ascending));
        View = view;
    }

    public ObservableCollection<ServiceItem> Items { get; } = [];
    public ObservableCollection<ServiceChange> Changes { get; } = [];
    public ICollectionView View { get; }
    public bool IsElevated { get; } = Elevation.IsElevated;
    public string[] Filters { get; } = ["Apps' services", "Running", "All services"];

    [ObservableProperty] private string _filter = "Apps' services";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "Loading…";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    partial void OnFilterChanged(string value) => ApplyFilter();
    partial void OnSearchChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        foreach (var item in Items) item.Shown = Matches(item);
    }

    private bool Matches(ServiceItem s)
    {
        bool filter = Filter switch
        {
            "Apps' services" => !s.Info.IsMicrosoft,
            "Running" => s.Info.IsRunning,
            _ => true,
        };
        return filter && (string.IsNullOrWhiteSpace(Search)
            || s.DisplayName.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || s.Info.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || (s.Info.Publisher?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false)
            || (s.Description?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    public async Task ActivateAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var list = await Task.Run(_manager.GetServices);
            var existing = Items.ToDictionary(i => i.Info.Name, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var info in list)
            {
                seen.Add(info.Name);
                if (existing.TryGetValue(info.Name, out var item)) item.Update(info);
                else
                {
                    var added = new ServiceItem(info, IsElevated, OnModePickedAsync);
                    added.Shown = Matches(added);
                    Items.Add(added);
                }
            }
            foreach (var gone in Items.Where(i => !seen.Contains(i.Info.Name)).ToList()) Items.Remove(gone);
            ApplyFilter();   // a service that started or stopped may now match "Running" or not
            int apps = list.Count(s => !s.IsMicrosoft);
            Summary = $"{list.Count} services, {list.Count(s => s.IsRunning)} running. {apps} come from installed apps rather than Windows.";
            LoadChanges();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void LoadChanges()
    {
        Changes.Clear();
        foreach (var c in _manager.History) Changes.Add(c);
    }

    private async Task OnModePickedAsync(ServiceItem item, StartMode mode)
    {
        if (mode == StartMode.Disabled)
        {
            var text = $"{item.DisplayName} won't be able to start at all, even when an app needs it.";
            if (item.Info.Dependents.Count > 0)
                text += $"\n\nThese depend on it and will stop working too:\n" + string.Join("\n", item.Info.Dependents.Take(8).Select(d => "•  " + d));
            text += "\n\nYou can revert this from the list at the top of the page.";
            var ask = new Wpf.Ui.Controls.MessageBox
            {
                Title = $"Disable {item.DisplayName}?",
                Content = text,
                PrimaryButtonText = "Disable",
                CloseButtonText = "Cancel",
            };
            if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
            {
                item.Update(item.Info);
                return;
            }
        }
        await RunAsync(item, () => _manager.SetStartMode(item.Info, mode), $"{item.DisplayName} set to {StartModes.Label(mode)}");
    }

    [RelayCommand]
    private Task StartAsync(ServiceItem item) => RunAsync(item, () => _manager.Start(item.Info), $"{item.DisplayName} started");

    [RelayCommand]
    private async Task StopAsync(ServiceItem item)
    {
        if (item.Info.Dependents.Count > 0)
        {
            var ask = new Wpf.Ui.Controls.MessageBox
            {
                Title = $"Stop {item.DisplayName}?",
                Content = "These services depend on it and will be stopped too:\n" + string.Join("\n", item.Info.Dependents.Take(8).Select(d => "•  " + d)),
                PrimaryButtonText = "Stop all",
                CloseButtonText = "Cancel",
            };
            if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        }
        await RunAsync(item, () => _manager.Stop(item.Info), $"{item.DisplayName} stopped");
    }

    [RelayCommand]
    private Task RestartAsync(ServiceItem item) => RunAsync(item, () => _manager.Restart(item.Info), $"{item.DisplayName} restarted");

    [RelayCommand]
    private async Task RevertAsync(ServiceChange change)
    {
        IsBusy = true;
        try
        {
            await Task.Run(() => _manager.Revert(change));
            Show(InfoBarSeverity.Success, "Reverted", $"{change.DisplayName} is back to {StartModes.Label(change.From)}.");
        }
        catch (InvalidOperationException e)
        {
            Show(InfoBarSeverity.Error, $"Couldn't revert {change.DisplayName}", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync();
    }

    private async Task RunAsync(ServiceItem item, Action action, string success)
    {
        IsBusy = true;
        try
        {
            await Task.Run(action);
            Show(InfoBarSeverity.Success, success, "");
        }
        catch (InvalidOperationException e)
        {
            Show(InfoBarSeverity.Error, $"Couldn't change {item.DisplayName}", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
        await RefreshAsync();
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
