using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Bloatware;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class BloatItem : ObservableObject
{
    public BloatItem(BloatApp app)
    {
        App = app;
        _isSelected = app.Group == BloatGroup.Safe && !app.CameBack && app.Package is not null;
        Icon = app.Package is { } p ? LoadLogo(p.LogoPath) : FileIcons.Get(app.Program?.IconPath);
    }

    public BloatApp App { get; }
    public string Name => App.Name;
    public string Description => App.Description;
    public string? Blocked => App.Blocked;
    public bool CameBack => App.CameBack;
    public bool IsStoreApp => App.Package is not null;
    public bool IsProgram => App.Program is not null;
    public bool CanUninstall => App.Blocked is null;
    public ImageSource? Icon { get; }
    [ObservableProperty] private bool _isSelected;

    private static ImageSource? LoadLogo(string? path)
    {
        if (path is null) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // don't keep the app's file open
            image.UriSource = new Uri(path);
            image.DecodePixelWidth = 48;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or FileFormatException)
        {
            return null;
        }
    }
}

public sealed record BloatGroupView(string Name, string Note, IReadOnlyList<BloatItem> Items);

public sealed record RemovedAppItem(RemovedApp App)
{
    public string Name => App.Name;
    public string When => $"Removed {App.RemovedAt:d}" + (App.Restoring ? "  ·  Finish installing it in the Microsoft Store" : "");
}

public partial class BloatwareViewModel(BloatwareService service, IInstalledAppsService programs) : ObservableObject
{
    private bool _loaded;

    public ObservableCollection<BloatGroupView> Groups { get; } = [];
    public ObservableCollection<RemovedAppItem> Removed { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(RemoveSelectedCommand), nameof(GetBackCommand), nameof(UninstallCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _summary = "Apps that came with Windows or your PC.";
    [ObservableProperty] private string _busyText = "";
    [ObservableProperty] private string _removeText = "Remove selected";
    [ObservableProperty] private bool _alsoNewUsers;
    [ObservableProperty] private bool _hasRemoved;
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    public bool IsAdmin => Elevation.IsElevated;
    public string NewUsersText => IsAdmin ? "Also for new accounts on this PC" : "Also for new accounts on this PC (needs administrator)";

    private IEnumerable<BloatItem> Items => Groups.SelectMany(g => g.Items);
    private List<BloatItem> Selected => Items.Where(i => i.IsSelected && i.IsStoreApp).ToList();
    private bool NotBusy() => !IsBusy;
    private bool CanRemove() => !IsBusy && Items.Any(i => i.IsSelected && i.IsStoreApp);

    public async Task ActivateAsync()
    {
        if (_loaded || IsBusy) return;
        _loaded = true;
        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task RefreshAsync() => WhileBusyAsync("Looking for apps", ScanAsync);

    private async Task WhileBusyAsync(string text, Func<Task> work)
    {
        IsBusy = true;
        BusyText = text;
        try
        {
            await work();
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or Win32Exception)
        {
            Show(InfoBarSeverity.Error, "That didn't work", e.Message);
        }
        finally
        {
            IsBusy = false;
            BusyText = "";
        }
    }

    private async Task ScanAsync()
    {
        var scan = await service.ScanAsync();
        // Keep the user's own ticks when the list is read again.
        var ticks = Items.Where(i => i.IsStoreApp).ToDictionary(i => i.App.Package!.FamilyName, i => i.IsSelected);
        foreach (var i in Items) i.PropertyChanged -= OnItemChanged;
        Groups.Clear();
        foreach (var (group, name, note) in GroupTexts)
        {
            var items = scan.Apps.Where(a => a.Group == group).Select(a => new BloatItem(a)).ToList();
            if (items.Count == 0) continue;
            foreach (var i in items)
            {
                if (i.App.Package is { } p && ticks.TryGetValue(p.FamilyName, out bool on)) i.IsSelected = on;
                i.PropertyChanged += OnItemChanged;
            }
            Groups.Add(new BloatGroupView(name, note, items));
        }
        Removed.Clear();
        foreach (var r in scan.Removed) Removed.Add(new RemovedAppItem(r));
        HasRemoved = Removed.Count > 0;

        int safe = scan.Apps.Count(a => a.Group == BloatGroup.Safe), back = scan.Apps.Count(a => a.CameBack);
        Summary = (safe == 0 ? "Nothing here that everyone should remove." : safe == 1 ? "1 app is safe to remove." : $"{safe} apps are safe to remove.")
            + (back == 0 ? "" : back == 1 ? " 1 app you removed came back." : $" {back} apps you removed came back.")
            + " Parts that Windows, games or your hardware need aren't listed.";
        UpdateRemove();
    }

    private static readonly (BloatGroup, string, string)[] GroupTexts =
    [
        (BloatGroup.Safe, "Safe to remove", "Nothing else depends on these."),
        (BloatGroup.Choice, "Your choice", "Useful to some people. Each one says what it's for or what you'd lose."),
        (BloatGroup.Maker, "From the PC maker", "Check what each one does before removing it."),
        (BloatGroup.Other, "Other Store apps", "Windows' everyday tools and apps you may have installed yourself. Nothing here is suggested for removal."),
    ];

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BloatItem.IsSelected)) UpdateRemove();
    }

    private void UpdateRemove()
    {
        int n = Selected.Count;
        RemoveText = n == 0 ? "Remove selected" : $"Remove selected ({n})";
        RemoveSelectedCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveSelectedAsync()
    {
        var chosen = Selected;
        bool newUsers = AlsoNewUsers && IsAdmin;
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = chosen.Count == 1 ? $"Remove {chosen[0].Name}?" : $"Remove {chosen.Count} apps?",
            Content = new System.Windows.Controls.ScrollViewer
            {
                MaxHeight = 360,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Content = new System.Windows.Controls.TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 16, 0),
                    Text = string.Join("\n", chosen.Select(c => "•  " + c.Name))
                        + "\n\nSettings and data these apps keep on this PC are deleted and can't be brought back. "
                        + "The apps themselves can usually be installed again from this page."
                        + (newUsers ? "\n\nAccounts created on this PC later won't get them either." : ""),
                },
            },
            PrimaryButtonText = "Remove",
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        ShowMessage = false;
        await WhileBusyAsync("Removing", async () =>
        {
            var results = await service.RemoveAsync(chosen.Select(c => c.App).ToList(), newUsers, new Progress<string>(t => BusyText = t));
            await ScanAsync();
            var failed = results.Where(r => r.Error is not null).ToList();
            var notes = results.Where(r => r.Note is not null).ToList();
            int done = results.Count - failed.Count;
            string text = string.Join("\n", failed.Select(r => $"{r.App.Name}: {r.Error}").Concat(notes.Select(r => $"{r.App.Name}: {r.Note}")));
            Show(failed.Count == 0 && notes.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                failed.Count == 0 ? (done == 1 ? $"{results[0].App.Name} was removed" : $"{done} apps were removed")
                    : $"{done} removed, {failed.Count} not removed",
                text);
        });
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task GetBackAsync(RemovedAppItem item) => WhileBusyAsync($"Bringing back {item.Name}", async () =>
    {
        if (await service.RestoreAsync(item.App))
        {
            Show(InfoBarSeverity.Success, $"{item.Name} is back", "");
        }
        else
        {
            Process.Start(new ProcessStartInfo(BloatwareService.StoreLink(item.App.FamilyName)) { UseShellExecute = true });
            Show(InfoBarSeverity.Informational, $"Install {item.Name} from the Microsoft Store",
                "Its page is opening in the Store. If the Store says it isn't available, Microsoft no longer offers it. Press Refresh here when you're done.");
        }
        await ScanAsync();
    });

    [RelayCommand]
    private Task KeepAsync(BloatItem item)
    {
        service.Keep(item.App);
        return IsBusy ? Task.CompletedTask : RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task UninstallAsync(BloatItem item)
    {
        if (item.App.Program is not { } program || item.Blocked is not null) return;
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Uninstall {item.Name}?",
            Content = $"{item.Description}\n\nThis runs {item.Name}'s own uninstaller. Some ask questions first, others start right away.",
            PrimaryButtonText = "Uninstall",
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        try
        {
            programs.StartUninstall(program)?.Dispose();
            Show(InfoBarSeverity.Informational, $"Uninstalling {item.Name}", "Finish any steps in its window, then press Refresh here.");
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            Show(InfoBarSeverity.Error, $"Couldn't start the uninstaller for {item.Name}", e.Message);
        }
    }

    [RelayCommand]
    private static void OpenTweaks() => ((App)Application.Current).ShowMainWindow(typeof(TweaksPage));

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
