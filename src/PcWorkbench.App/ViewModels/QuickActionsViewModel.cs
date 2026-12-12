using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using PcWorkbench.App.CommandBar;
using PcWorkbench.App.Services;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Network;
using PcWorkbench.Core.Recovery;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class QuickAction : ObservableObject
{
    public required string Title { get; init; }
    public required SymbolRegular Icon { get; init; }
    public required IAsyncRelayCommand Command { get; init; }
    public Func<string>? Describe { get; init; }

    [ObservableProperty] private string _subtitle = "";

    public void Refresh()
    {
        if (Describe is null) return;
        try { Subtitle = Describe(); } catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}

/// <summary>One-click actions on the Dashboard; the same operations as the command bar.</summary>
public partial class QuickActionsViewModel : ObservableObject
{
    private readonly IServiceProvider _services;

    public QuickActionsViewModel(IServiceProvider services)
    {
        _services = services;
        var net = services.GetRequiredService<INetworkService>();
        var restore = services.GetRequiredService<IRestorePointService>();
        var settings = services.GetRequiredService<ISettingsStore>();

        Actions =
        [
            Make("Scan for junk", SymbolRegular.Broom24, () => "Preview, then clean",
                () => OpenAndRun<CleanerViewModel>(typeof(CleanerPage), vm => vm.ScanCommand)),
            Make("Empty Recycle Bin", SymbolRegular.Delete24,
                () => SystemActions.RecycleBinSize() is var (bytes, n) && n > 0 ? $"{n:N0} item{(n == 1 ? "" : "s")}, {ByteSize.Format(bytes)}" : "Already empty",
                EmptyRecycleBinAsync),
            Make("App updates", SymbolRegular.ArrowCircleUp24,
                () => services.GetRequiredService<AppUpdatesViewModel>().AvailableCount is var n and >= 0
                    ? (n == 0 ? "All up to date" : $"{n} waiting at last check")
                    : "Check with winget",
                () => OpenAndRun<AppUpdatesViewModel>(typeof(AppUpdatesPage), vm => vm.CheckCommand)),
            Make("Driver updates", SymbolRegular.ArrowSync24, () => "From Windows Update",
                () => OpenAndRun<DriversViewModel>(typeof(DriversPage), vm => vm.CheckCommand)),
            Make("Create restore point", SymbolRegular.History24,
                () => restore.GetLatest() is { } p ? $"Last: {Ago(p.Created)}" : Elevation.IsElevated ? "None yet" : "Needs administrator",
                async () =>
                {
                    Show(InfoBarSeverity.Informational, "Creating a restore point…", "This can take a minute.");
                    var r = await Task.Run(() => restore.Create("PcWorkbench manual restore point"));
                    Show(r.IsCovered ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                        r.IsCovered ? "Restore point ready" : "No restore point", r.Message);
                }),
            Make("Clear DNS cache", SymbolRegular.ArrowReset24, () => "Fixes stuck websites",
                async () =>
                {
                    bool ok = await Task.Run(net.FlushDns);
                    Show(ok ? InfoBarSeverity.Success : InfoBarSeverity.Error, ok ? "DNS cache cleared" : "Couldn't clear the DNS cache", "");
                }),
            Make("Restart Explorer", SymbolRegular.ArrowRepeatAll24, () => "If the taskbar is stuck", RestartExplorerAsync),
            Make("Test latency", SymbolRegular.Timer24, () => "Ping router and web",
                () => OpenAndRun<NetworkViewModel>(typeof(NetworkPage), vm => vm.TestLatencyCommand)),
            Make("What changed", SymbolRegular.ShieldCheckmark24, () => "Sentinel's change log",
                () => { ((App)Application.Current).ShowMainWindow(typeof(SentinelPage)); return Task.CompletedTask; }),
            Make("Command bar", SymbolRegular.Search24,
                () => settings.Current.CommandBarHotkey is { } h && h != "Off" ? h : "Type a command",
                () => { ((App)Application.Current).ShowCommandBar(null); return Task.CompletedTask; }),
        ];
    }

    public ObservableCollection<QuickAction> Actions { get; }

    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    /// <summary>Re-reads subtitles (bin size, update count…) off the UI thread.</summary>
    public async Task RefreshAsync()
    {
        var subtitles = await Task.Run(() => Actions.Select(a =>
        {
            try { return a.Describe?.Invoke(); } catch (Exception e) when (e is not OutOfMemoryException) { return null; }
        }).ToList());
        for (int i = 0; i < Actions.Count; i++)
            if (subtitles[i] is { } s) Actions[i].Subtitle = s;
    }

    private static QuickAction Make(string title, SymbolRegular icon, Func<string> describe, Func<Task> run) =>
        new() { Title = title, Icon = icon, Describe = describe, Command = new AsyncRelayCommand(run) };

    private Task OpenAndRun<TVm>(Type page, Func<TVm, System.Windows.Input.ICommand> pick) where TVm : notnull
    {
        ((App)Application.Current).ShowMainWindow(page);
        _ = Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var cmd = pick(_services.GetRequiredService<TVm>());
            if (cmd.CanExecute(null)) cmd.Execute(null);
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        return Task.CompletedTask;
    }

    private async Task EmptyRecycleBinAsync()
    {
        var (bytes, n) = await Task.Run(SystemActions.RecycleBinSize);
        if (n == 0)
        {
            Show(InfoBarSeverity.Informational, "Recycle Bin is already empty", "");
            return;
        }
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Empty the Recycle Bin?",
            Content = $"Permanently deletes {n:N0} item{(n == 1 ? "" : "s")} ({ByteSize.Format(bytes)}). This can't be undone.",
            PrimaryButtonText = "Empty",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        bool ok = await Task.Run(SystemActions.EmptyRecycleBin);
        Show(ok ? InfoBarSeverity.Success : InfoBarSeverity.Error,
            ok ? $"Freed {ByteSize.Format(bytes)}" : "Couldn't empty the Recycle Bin", "");
        await RefreshAsync();
    }

    private async Task RestartExplorerAsync()
    {
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Restart Explorer?",
            Content = "The taskbar and all File Explorer windows close and reopen. Your apps keep running.",
            PrimaryButtonText = "Restart",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        await Task.Run(SystemActions.RestartExplorer);
        Show(InfoBarSeverity.Success, "Explorer restarted", "");
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }

    private static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        return d.TotalHours < 1 ? "just now"
            : d.TotalDays < 1 ? $"{(int)d.TotalHours} h ago"
            : d.TotalDays < 2 ? "yesterday"
            : $"{(int)d.TotalDays} days ago";
    }
}
