using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using PcWorkbench.App.Services;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed class SentinelChangeItem(SentinelChange change)
{
    public SentinelChange Change { get; } = change;
    public string Title => Change.Title;
    public string Name => Change.Name;

    public string? Details => Change.Type == ChangeType.Changed && Change.OldDetail is not null
        ? $"Was: {Change.OldDetail}\nNow: {Change.Detail}"
        : Change.Detail;

    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

    public string When
    {
        get
        {
            var t = Change.Time;
            if (t.Date == DateTime.Today) return "Today " + t.ToString("HH:mm");
            if (t.Date == DateTime.Today.AddDays(-1)) return "Yesterday " + t.ToString("HH:mm");
            return t.ToString("d MMM, HH:mm");
        }
    }

    public SymbolRegular Icon => Change.Kind switch
    {
        WatchKind.Startup => SymbolRegular.Rocket24,
        WatchKind.Service => SymbolRegular.Settings24,
        WatchKind.Task => SymbolRegular.CalendarClock24,
        WatchKind.ContextMenu => SymbolRegular.CursorClick24,
        WatchKind.App => SymbolRegular.Apps24,
        WatchKind.Hosts => SymbolRegular.Globe24,
        WatchKind.DefenderExclusion => SymbolRegular.ShieldError24,
        WatchKind.Privacy => SymbolRegular.Eye24,
        WatchKind.Crash => SymbolRegular.ErrorCircle24,
        _ => SymbolRegular.Info24,
    };

    public bool IsWarning => Change.Kind is WatchKind.DefenderExclusion or WatchKind.Hosts or WatchKind.Crash && Change.Type != ChangeType.Removed;

    public string? ReviewLabel => Change.Type == ChangeType.Removed && Change.Kind != WatchKind.Hosts ? null : Change.Kind switch
    {
        WatchKind.Startup => "Startup apps",
        WatchKind.Service => "Services",
        WatchKind.Task => "Task Scheduler",
        WatchKind.ContextMenu => "Right-click menu",
        WatchKind.App => "Installed apps",
        WatchKind.Hosts => "Show file",
        WatchKind.DefenderExclusion => "Windows Security",
        WatchKind.Privacy => "Privacy radar",
        WatchKind.Crash => "Crashes",
        _ => null,
    };

    public bool CanReview => ReviewLabel is not null;
}

public partial class SentinelViewModel : ObservableObject
{
    private const int MaxEarlierShown = 150;

    private readonly SentinelEngine _engine;
    private readonly SentinelWatcher _watcher;
    private readonly ISettingsStore _settings;
    private readonly IServiceProvider _services;
    private bool _loading;

    public SentinelViewModel(SentinelEngine engine, SentinelWatcher watcher, ISettingsStore settings, IServiceProvider services)
    {
        _engine = engine;
        _watcher = watcher;
        _settings = settings;
        _services = services;
        _loading = true;
        Enabled = settings.Current.SentinelEnabled;
        Notify = settings.Current.SentinelNotify;
        _loading = false;
        watcher.Checked += (_, r) => { if (r.Note is not null) Note = r.Note; Reload(); };
    }

    public ObservableCollection<SentinelChangeItem> New { get; } = [];
    public ObservableCollection<SentinelChangeItem> Earlier { get; } = [];
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private bool _notify;
    [ObservableProperty] private string _status = "Not checked yet.";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private bool _hasNew;
    [ObservableProperty] private bool _hasEarlier;
    [ObservableProperty] private bool _nothingYet;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand))]
    private bool _isChecking;

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading) _settings.Update(s => s.SentinelEnabled = value);
        UpdateStatus();
    }

    partial void OnNotifyChanged(bool value)
    {
        if (!_loading) _settings.Update(s => s.SentinelNotify = value);
    }

    public async Task ActivateAsync()
    {
        Reload();
        if (_engine.LastCheck is null) await CheckNowAsync();
    }

    private bool CanCheck() => !IsChecking;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private async Task CheckNowAsync()
    {
        IsChecking = true;
        Status = "Checking startup entries, services, tasks, right-click entries, apps, hosts file…";
        try
        {
            var r = await _watcher.CheckNowAsync(notify: false);
            if (r?.Note is not null) Note = r.Note;
        }
        finally
        {
            IsChecking = false;
            Reload();
        }
    }

    public void Reload()
    {
        var all = _engine.Changes;
        New.Clear();
        Earlier.Clear();
        foreach (var c in all.Where(c => !c.Acknowledged)) New.Add(new SentinelChangeItem(c));
        foreach (var c in all.Where(c => c.Acknowledged).Take(MaxEarlierShown)) Earlier.Add(new SentinelChangeItem(c));
        HasNew = New.Count > 0;
        HasEarlier = Earlier.Count > 0;
        NothingYet = !HasNew && !HasEarlier;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (IsChecking) return;
        if (!Enabled)
        {
            Status = "Paused. Turn it on to be told when something new sets itself up to run.";
            return;
        }
        if (_engine.LastCheck is not { } last)
        {
            Status = "Not checked yet.";
            return;
        }
        string since = _engine.WatchingSince is { } w ? $" since {w:d MMM, HH:mm}" : "";
        Status = $"Watching {_engine.WatchedCount} items{since}. Last check {last:HH:mm}, next about {last + SentinelWatcher.Interval:HH:mm}.";
    }

    [RelayCommand]
    private void Acknowledge(SentinelChangeItem item)
    {
        _engine.Acknowledge([item.Change.Id]);
        Reload();
    }

    [RelayCommand]
    private void AcknowledgeAll()
    {
        _engine.Acknowledge(New.Select(n => n.Change.Id));
        Reload();
    }

    [RelayCommand]
    private async Task StartOverAsync()
    {
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Start watching from now?",
            Content = "Sentinel forgets what it has seen so far and takes a fresh snapshot. The list of past changes is cleared too.",
            PrimaryButtonText = "Start over",
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        _engine.ResetBaseline();
        _engine.ClearLog();
        Note = null;
        await CheckNowAsync();
    }

    [RelayCommand]
    private void Review(SentinelChangeItem item)
    {
        var app = (App)Application.Current;
        string name = item.Change.Name;
        switch (item.Change.Kind)
        {
            case WatchKind.Startup:
                app.ShowMainWindow(typeof(StartupPage));
                _services.GetRequiredService<StartupViewModel>().Search = name;
                break;
            case WatchKind.Service:
                app.ShowMainWindow(typeof(ServicesPage));
                var services = _services.GetRequiredService<ServicesViewModel>();
                services.Filter = "All services";
                services.Search = item.Change.Key;
                break;
            case WatchKind.ContextMenu:
                app.ShowMainWindow(typeof(ContextMenuPage));
                _services.GetRequiredService<ContextMenuViewModel>().Search = name;
                break;
            case WatchKind.App:
                app.ShowMainWindow(typeof(AppsPage));
                _services.GetRequiredService<AppsViewModel>().Search = name;
                break;
            case WatchKind.Task:
                Start("mmc.exe", "taskschd.msc");
                break;
            case WatchKind.Hosts:
                Start("explorer.exe", $"/select,\"{SentinelSources.HostsPath}\"");
                break;
            case WatchKind.Privacy:
                app.ShowMainWindow(typeof(PrivacyPage));
                _services.GetRequiredService<PrivacyViewModel>().Search = name;
                break;
            case WatchKind.Crash:
                app.ShowMainWindow(typeof(CrashesPage));
                break;
            case WatchKind.DefenderExclusion:
                Process.Start(new ProcessStartInfo("windowsdefender://threatsettings") { UseShellExecute = true });
                break;
        }
    }

    private static void Start(string file, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception) { }
    }
}
