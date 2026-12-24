using System.IO;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Common;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class AppItem(InstalledApp app) : ObservableObject
{
    public InstalledApp App { get; } = app;
    public string Name => App.Name;
    public string Publisher => App.Publisher ?? "Unknown publisher";
    public string Version => App.Version ?? "";
    public string Size => App.SizeBytes is long b ? ByteSize.Format(b) : "";
    public long SizeSort => App.SizeBytes ?? -1;
    public string Installed => App.InstallDate?.ToString("d") ?? "";
    public DateTime DateSort => App.InstallDate ?? DateTime.MinValue;
    public string Scope => App.Scope == AppScope.User ? "Just you" : "All users";
    public string Details => string.Join("  ·  ", new[] { Publisher, App.Version, Scope }.Where(x => !string.IsNullOrWhiteSpace(x)));
    [ObservableProperty] private ImageSource? _icon;
}

public partial class AppsViewModel : ObservableObject
{
    private readonly IInstalledAppsService _service;
    private bool _loaded;

    public ObservableCollection<AppItem> Items { get; } = [];
    public ICollectionView View { get; }
    public string[] SortOptions { get; } = ["Name", "Size (largest first)", "Install date (newest first)"];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isLoading;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _sortBy = "Name";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    public AppsViewModel(IInstalledAppsService service)
    {
        _service = service;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is AppItem a && (string.IsNullOrWhiteSpace(Search)
            || a.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || a.Publisher.Contains(Search, StringComparison.OrdinalIgnoreCase));
        ApplySort();
    }

    partial void OnSearchChanged(string value) => View.Refresh();
    partial void OnSortByChanged(string value) => ApplySort();

    private void ApplySort()
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            View.SortDescriptions.Add(SortBy switch
            {
                "Size (largest first)" => new SortDescription(nameof(AppItem.SizeSort), ListSortDirection.Descending),
                "Install date (newest first)" => new SortDescription(nameof(AppItem.DateSort), ListSortDirection.Descending),
                _ => new SortDescription(nameof(AppItem.Name), ListSortDirection.Ascending),
            });
        }
    }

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
        try
        {
            var apps = await Task.Run(_service.GetApps);
            Items.Clear();
            foreach (var a in apps) Items.Add(new AppItem(a));
            long total = apps.Sum(a => a.SizeBytes ?? 0);
            Summary = $"{apps.Count} apps installed · {ByteSize.Format(total)} reported by their installers. Store apps and apps that came with Windows are on the Bloatware page.";
        }
        finally
        {
            IsLoading = false;
        }
        // Icons last, a few at a time, so the list appears immediately.
        foreach (var item in Items.ToList())
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            item.Icon = FileIcons.Get(item.App.IconPath);
        }
    }

    [RelayCommand]
    private async Task UninstallAsync(AppItem item)
    {
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Uninstall {item.Name}?",
            Content = $"This opens {item.Name}'s own uninstaller. Follow its steps to finish; it may ask for administrator permission.",
            PrimaryButtonText = "Uninstall",
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        try
        {
            var process = _service.StartUninstall(item.App);
            Show(InfoBarSeverity.Informational, $"Uninstalling {item.Name}",
                "Finish the steps in the uninstaller window. This list refreshes when it closes.");
            if (process is not null)
            {
                process.EnableRaisingEvents = true;
                process.Exited += (_, _) => Application.Current?.Dispatcher.InvokeAsync(async () =>
                {
                    await Task.Delay(1500); // some uninstallers finish in a child process
                    await RefreshAsync();
                    bool gone = Items.All(i => i.App.RegistryKey != item.App.RegistryKey);
                    Show(gone ? InfoBarSeverity.Success : InfoBarSeverity.Informational,
                        gone ? $"{item.Name} was removed" : $"{item.Name} is still installed",
                        gone ? "" : "The uninstaller closed without removing it, or it's still finishing. Press Refresh to check again.");
                });
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Show(InfoBarSeverity.Error, $"Couldn't start the uninstaller for {item.Name}", e.Message);
        }
    }

    [RelayCommand]
    private static void OpenLocation(AppItem item)
    {
        string? dir = item.App.InstallLocation is { Length: > 0 } loc && Directory.Exists(loc) ? loc
            : item.App.IconPath is { } icon ? Path.GetDirectoryName(icon) : null;
        if (dir is not null) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
