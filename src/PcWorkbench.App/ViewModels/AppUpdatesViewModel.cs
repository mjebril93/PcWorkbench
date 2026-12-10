using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.AppUpdates;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class AppUpdateItem(AppUpgrade upgrade) : ObservableObject
{
    public AppUpgrade Upgrade { get; } = upgrade;
    public string Name => Upgrade.Name;
    public string Versions => $"{Upgrade.Version}  →  {Upgrade.Available}";
    public string Id => Upgrade.Id;

    [ObservableProperty] private bool _isSelected = true;
    [ObservableProperty] private ImageSource? _icon;
    /// <summary>Waiting / Downloading 34 MB / Updated / the failure reason.</summary>
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _isDone;
    [ObservableProperty] private bool _isFailed;
}

public partial class AppUpdatesViewModel : ObservableObject
{
    private readonly IAppUpdater _updater;
    private readonly ISettingsStore _settings;
    private readonly IInstalledAppsService _installed;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public AppUpdatesViewModel(IAppUpdater updater, ISettingsStore settings, IInstalledAppsService installed)
    {
        _updater = updater;
        _settings = settings;
        _installed = installed;
    }

    public ObservableCollection<AppUpdateItem> Updates { get; } = [];
    public ObservableCollection<AppUpdateItem> Ignored { get; } = [];
    public bool IsAvailable => _updater.IsAvailable;
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(UpdateSelectedCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _isUpdating;
    [ObservableProperty] private string _summary = "Checking…";
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;
    [ObservableProperty] private bool _hasIgnored;

    /// <summary>Count for the command bar / dashboard; -1 until the first check finishes.</summary>
    public int AvailableCount { get; private set; } = -1;

    public async Task ActivateAsync()
    {
        if (_loaded) return;
        _loaded = true;
        if (!IsAvailable)
        {
            Summary = "winget isn't installed on this PC. Install \"App Installer\" from the Microsoft Store to use this page.";
            return;
        }
        await CheckAsync();
    }

    private bool CanCheck() => !IsBusy && IsAvailable;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    public async Task CheckAsync()
    {
        IsBusy = true;
        BusyText = "Asking winget for newer versions… (about 10 seconds)";
        ShowMessage = false;
        try
        {
            var list = await _updater.ScanAsync();
            var ignored = _settings.Current.IgnoredAppUpdates.ToHashSet(StringComparer.OrdinalIgnoreCase);
            Updates.Clear();
            Ignored.Clear();
            foreach (var u in list.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase))
                (ignored.Contains(u.Id) ? Ignored : Updates).Add(Track(new AppUpdateItem(u)));
            HasIgnored = Ignored.Count > 0;
            AvailableCount = Updates.Count;
            UpdateSummary();
            _ = LoadIconsAsync();
        }
        catch (InvalidOperationException e)
        {
            Summary = "Couldn't check for updates.";
            Show(InfoBarSeverity.Error, "winget failed", e.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateSummary()
    {
        Summary = Updates.Count == 0
            ? "Everything winget knows about is up to date."
            : $"{Updates.Count} app{(Updates.Count == 1 ? " has" : "s have")} a newer version." +
              (HasIgnored ? $" {Ignored.Count} ignored." : "");
    }

    /// <summary>Borrow icons from the installed-apps list, matched by name.</summary>
    private async Task LoadIconsAsync()
    {
        var apps = await Task.Run(() => { try { return _installed.GetApps(); } catch (Exception) { return []; } });
        foreach (var item in Updates.Concat(Ignored).ToList())
        {
            var match = apps.FirstOrDefault(a => string.Equals(a.Name, item.Name, StringComparison.OrdinalIgnoreCase))
                        ?? apps.FirstOrDefault(a => item.Name.Length >= 4 && a.Name.StartsWith(item.Name.TrimEnd('…', ' '), StringComparison.OrdinalIgnoreCase));
            if (match?.IconPath is { } path) item.Icon = FileIcons.Get(path);
            await Task.Yield();
        }
    }

    private bool CanUpdate() => !IsBusy && Updates.Any(u => u.IsSelected && !u.IsDone);

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private async Task UpdateSelectedAsync()
    {
        var chosen = Updates.Where(u => u.IsSelected && !u.IsDone).ToList();
        if (chosen.Count == 0) return;
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Update {chosen.Count} app{(chosen.Count == 1 ? "" : "s")}?",
            Content = string.Join("\n", chosen.Take(12).Select(c => $"•  {c.Name}   {c.Versions}")) +
                      (chosen.Count > 12 ? $"\n…and {chosen.Count - 12} more" : "") +
                      "\n\nClose these apps first: an installer may close a running app, or fail while it's open." +
                      (IsElevated ? "" : "\nSome installers will show a Windows admin prompt; PcWorkbench isn't running as administrator."),
            PrimaryButtonText = "Update",
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        IsBusy = true;
        IsUpdating = true;
        _cts = new CancellationTokenSource();
        foreach (var c in chosen) { c.Status = "Waiting"; c.IsFailed = false; }
        var outcomes = new List<UpgradeOutcome>();
        try
        {
            int i = 0;
            foreach (var item in chosen)
            {
                if (_cts.IsCancellationRequested) { item.Status = null; continue; }
                i++;
                BusyText = $"Updating {item.Name} ({i} of {chosen.Count})…";
                item.IsWorking = true;
                item.Status = "Starting…";
                var progress = new Progress<string>(t => item.Status = t);
                var outcome = await _updater.UpgradeAsync(item.Upgrade, progress, _cts.Token);
                outcomes.Add(outcome);
                item.IsWorking = false;
                item.Status = outcome.Message;
                item.IsDone = outcome.Status is UpgradeStatus.Updated or UpgradeStatus.NeedsRestart;
                item.IsFailed = outcome.Status == UpgradeStatus.Failed;
                if (item.IsDone) item.IsSelected = false;
            }
        }
        finally
        {
            IsBusy = false;
            IsUpdating = false;
            _cts.Dispose();
            _cts = null;
        }

        int ok = outcomes.Count(o => o.Status is UpgradeStatus.Updated or UpgradeStatus.NeedsRestart);
        int failed = outcomes.Count(o => o.Status == UpgradeStatus.Failed);
        bool restart = outcomes.Any(o => o.Status == UpgradeStatus.NeedsRestart);
        Show(failed == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
            $"Updated {ok} of {chosen.Count}",
            (failed > 0 ? $"{failed} failed: see the reason next to each one. " : "") + (restart ? "Restart the PC to finish some updates." : ""));
        AvailableCount = Updates.Count(u => !u.IsDone);
        UpdateSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Cancel()
    {
        // Stops after the current app: killing an installer half-way can leave an app broken.
        _cts?.Cancel();
        BusyText = "Stopping after the current app…";
    }

    [RelayCommand]
    private void Ignore(AppUpdateItem item)
    {
        if (IsBusy) return;
        _settings.Update(s => s.IgnoredAppUpdates = s.IgnoredAppUpdates.Append(item.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        Updates.Remove(item);
        item.IsSelected = false;
        Ignored.Add(item);
        HasIgnored = true;
        AvailableCount = Updates.Count;
        UpdateSummary();
        UpdateSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void Unignore(AppUpdateItem item)
    {
        if (IsBusy) return;
        _settings.Update(s => s.IgnoredAppUpdates = s.IgnoredAppUpdates.Where(id => !string.Equals(id, item.Id, StringComparison.OrdinalIgnoreCase)).ToArray());
        Ignored.Remove(item);
        item.IsSelected = true;
        Updates.Add(item);
        HasIgnored = Ignored.Count > 0;
        AvailableCount = Updates.Count;
        UpdateSummary();
        UpdateSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SelectAll(string? value)
    {
        bool on = value != "none";
        foreach (var u in Updates.Where(u => !u.IsDone)) u.IsSelected = on;
        UpdateSelectedCommand.NotifyCanExecuteChanged();
    }

    private AppUpdateItem Track(AppUpdateItem item)
    {
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AppUpdateItem.IsSelected)) UpdateSelectedCommand.NotifyCanExecuteChanged();
        };
        return item;
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
