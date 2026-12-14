using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using PcWorkbench.App.Services;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Boot;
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
    /// <summary>Its program is gone, and this copy is allowed to change it.</summary>
    public bool CanRemove => IsMissing && CanToggle;
    public bool ShowToggle => !IsMissing;
    public string RemoveToolTip => CanToggle ? "Remove this left-over entry (saved first, can be put back)" : "Restart as administrator to remove this entry";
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

/// <summary>A startup entry removed earlier, which can be put back.</summary>
public sealed record RemovedItem(RemovedStartup Saved)
{
    public string Name => Saved.Name;
    public string Detail => $"Removed {Saved.Removed:d MMM yyyy} · {Saved.Command}";
}

/// <summary>One bar in the start-up time chart.</summary>
public sealed record BootBar(double Height, string Tip, Brush Fill);

/// <summary>Something that slowed starts down, on the Boot time card.</summary>
public sealed partial class BootCulpritItem(BootCulprit culprit, int starts, StartupItem? startup) : ObservableObject
{
    public BootCulprit Culprit { get; } = culprit;
    public string Name => Culprit.Friendly;
    public string Kind => BootAnalysis.KindLabel(Culprit.Kind);
    public string Detail => $"About +{BootAnalysis.Duration(Culprit.AverageDelayMs)} each time · in {Culprit.Starts} of the last {starts} starts" +
                            (Culprit.Friendly.Equals(Culprit.Name, StringComparison.OrdinalIgnoreCase) ? "" : $" · {Culprit.Name}");
    public string Advice => Startup is { IsEnabled: false } ? "Already switched off at startup." : BootAnalysis.Advice(Culprit.Kind);
    public StartupItem? Startup { get; } = startup;
    public bool CanDisable => Startup is { IsEnabled: true, CanToggle: true };
    public bool IsDriver => Culprit.Kind == SlowdownKind.Driver;
    public bool IsService => Culprit.Kind == SlowdownKind.Service;
    public void Changed()
    {
        OnPropertyChanged(nameof(CanDisable));
        OnPropertyChanged(nameof(Advice));
    }
}

public partial class StartupViewModel : ObservableObject
{
    private readonly IStartupManager _manager;
    private readonly BootService _boot;
    private readonly StartupRemover _remover;
    private readonly IServiceProvider _services;
    private bool _loaded;

    // ---- Boot time card

    public bool BootNeedsAdmin { get; } = !BootService.CanRead;
    [ObservableProperty] private bool _hasBoots;
    [ObservableProperty] private string _bootHeadline = "Reading Windows' start-up records…";
    [ObservableProperty] private string? _bootTrend;
    [ObservableProperty] private string? _bootChartLabel;
    public ObservableCollection<BootBar> BootBars { get; } = [];
    public ObservableCollection<BootCulpritItem> BootCulprits { get; } = [];
    [ObservableProperty] private bool _hasCulprits;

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

    public ObservableCollection<RemovedItem> RemovedItems { get; } = [];
    [ObservableProperty] private bool _hasRemoved;
    [ObservableProperty] private string? _leftoverText;
    [ObservableProperty] private int _leftoverCount;

    public StartupViewModel(IStartupManager manager, BootService boot, IServiceProvider services, StartupRemover remover)
    {
        _manager = manager;
        _remover = remover;
        _boot = boot;
        _services = services;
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
        await LoadBootAsync();
    }

    private async Task LoadBootAsync()
    {
        if (BootNeedsAdmin)
        {
            BootHeadline = "Windows only lets administrator programs read how long each start took. Restart PcWorkbench as administrator to see it.";
            return;
        }
        var h = await Task.Run(() => _boot.Get(fresh: true));
        HasBoots = h.Boots.Count > 0;
        BootHeadline = BootAnalysis.Headline(h, DateTime.Now);
        BootTrend = BootAnalysis.Trend(h, DateTime.Now);

        BootBars.Clear();
        var recent = h.Boots.Take(30).Reverse().ToList();
        double max = Math.Max(1, recent.Count == 0 ? 1 : recent.Max(b => b.TotalMs));
        var normal = (Brush)Application.Current.FindResource("SystemAccentColorPrimaryBrush");
        var slow = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D));
        var update = new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
        foreach (var b in recent)
        {
            double? usual = BootAnalysis.UsualBefore(b, h);
            bool clearlySlower = BootAnalysis.IsClearlySlower(b, usual);
            string tip = $"{b.Start:ddd d MMM, HH:mm}: {BootAnalysis.Duration(b.TotalMs)} (desktop after {BootAnalysis.Duration(b.DesktopMs)})" +
                         (b.AfterUpdate ? "\nFinished installing Windows updates" : clearlySlower ? $"\n{BootAnalysis.Duration(b.TotalMs - usual!.Value)} slower than usual" : "");
            if (BootAnalysis.CulpritsOf(b, h).FirstOrDefault(c => c.DelayMs >= 1000) is { } worst)
                tip += $"\nSlowest: {worst.Friendly}, +{BootAnalysis.Duration(worst.DelayMs)}";
            BootBars.Add(new BootBar(Math.Max(4, 80 * b.TotalMs / max), tip, b.AfterUpdate ? update : clearlySlower ? slow : normal));
        }
        BootChartLabel = recent.Count switch
        {
            0 => null,
            1 => "1 start recorded",
            _ => $"Last {recent.Count} starts, oldest on the left · red: clearly slower than usual · grey: finishing Windows updates",
        };

        BootCulprits.Clear();
        int starts = h.Boots.Count(b => b.Start >= DateTime.Now.AddDays(-30));
        foreach (var c in BootAnalysis.TopCulprits(h, DateTime.Now.AddDays(-30), 4))
            BootCulprits.Add(new BootCulpritItem(c, starts, c.Kind == SlowdownKind.App ? MatchStartup(c.Name) : null));
        HasCulprits = BootCulprits.Count > 0;
    }

    /// <summary>The startup entry that runs this program (Windows names it by file name).</summary>
    private StartupItem? MatchStartup(string exe) =>
        Items.FirstOrDefault(i => i.Entry.ExecutablePath is { } p && System.IO.Path.GetFileName(p).Equals(System.IO.Path.GetFileName(exe), StringComparison.OrdinalIgnoreCase));

    [RelayCommand]
    private async Task DisableCulpritAsync(BootCulpritItem item)
    {
        if (item.Startup is not { IsEnabled: true, CanToggle: true } s) return;
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Stop {s.Name} starting with Windows?",
            Content = $"{s.Name} won't open by itself when you sign in. Nothing is uninstalled, and you can still open it yourself. " +
                      "Switch it back on any time in the list below.",
            PrimaryButtonText = "Switch off at startup",
            CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        s.IsEnabled = false;   // runs the same switch as the list below (saves the original first, can be undone)
        await Task.Delay(300);
        item.Changed();
    }

    [RelayCommand]
    private void OpenCulpritPage(BootCulpritItem item)
    {
        var app = (App)Application.Current;
        if (item.IsDriver)
        {
            app.ShowMainWindow(typeof(DriversPage));
            _services.GetRequiredService<DriversViewModel>().Search = System.IO.Path.GetFileNameWithoutExtension(item.Culprit.Name);
        }
        else if (item.IsService)
        {
            app.ShowMainWindow(typeof(ServicesPage));
            _services.GetRequiredService<ServicesViewModel>().Search = item.Culprit.Name;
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
        int enabled = Items.Count(i => i.IsEnabled && !i.IsMissing);
        Summary = $"{Items.Count} startup items · {enabled} run when you sign in. Disabling only stops the auto-start; nothing is uninstalled.";
        var dead = Items.Where(i => i.IsMissing).ToList();
        LeftoverCount = dead.Count(i => i.CanRemove);
        LeftoverText = dead.Count == 0 ? null
            : (dead.Count == 1 ? "1 entry starts a program that no longer exists" : $"{dead.Count} entries start programs that no longer exist") +
              ", usually left behind by an uninstalled app. Removing them is safe: each is saved first and can be put back below." +
              (LeftoverCount == 0 ? (dead.Count == 1 ? " It needs administrator to remove." : $" All {dead.Count} need administrator to remove.")
               : LeftoverCount < dead.Count ? $" {dead.Count - LeftoverCount} of them need administrator to remove." : "");
        RemovedItems.Clear();
        foreach (var r in _remover.Removed().OrderByDescending(r => r.Removed)) RemovedItems.Add(new RemovedItem(r));
        HasRemoved = RemovedItems.Count > 0;
    }

    [RelayCommand]
    private async Task RemoveAsync(StartupItem item)
    {
        if (!item.CanRemove) return;
        if (!await ConfirmAsync($"Remove {item.Name}?",
                $"It starts a program that no longer exists:\n{item.Command}\n\nThe entry is saved first, so you can put it back from this page.",
                "Remove")) return;
        await RemoveEntriesAsync([item]);
    }

    [RelayCommand]
    private async Task RemoveAllLeftoversAsync()
    {
        var dead = Items.Where(i => i.CanRemove).ToList();
        if (dead.Count == 0) return;
        if (!await ConfirmAsync($"Remove {dead.Count} left-over {(dead.Count == 1 ? "entry" : "entries")}?",
                "These start programs that no longer exist:\n" + string.Join("\n", dead.Take(12).Select(d => "• " + d.Name)) + (dead.Count > 12 ? "\n…" : "") +
                "\n\nEach is saved first, so you can put it back from this page.", "Remove all")) return;
        await RemoveEntriesAsync(dead);
    }

    private async Task RemoveEntriesAsync(IReadOnlyList<StartupItem> items)
    {
        ShowError = false;
        var failed = new List<string>();
        foreach (var item in items)
        {
            try
            {
                await Task.Run(() => _remover.Remove(item.Entry));
                Items.Remove(item);
            }
            catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException
                                          or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
            {
                failed.Add($"{item.Name}: {e.Message}");
            }
        }
        if (failed.Count > 0)
        {
            ErrorMessage = "Couldn't remove " + string.Join("; ", failed);
            ShowError = true;
        }
        UpdateSummary();
    }

    [RelayCommand]
    private async Task PutBackAsync(RemovedItem item)
    {
        ShowError = false;
        try
        {
            await Task.Run(() => _remover.Restore(item.Saved));
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or IOException
                                      or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
        {
            ErrorMessage = $"Couldn't put back {item.Name}: {e.Message}" + (Elevation.IsElevated ? "" : " (entries for all users and tasks need administrator)");
            ShowError = true;
            return;
        }
        await RefreshAsync();
    }

    private static async Task<bool> ConfirmAsync(string title, string text, string yes)
    {
        var ask = new Wpf.Ui.Controls.MessageBox { Title = title, Content = text, PrimaryButtonText = yes, CloseButtonText = "Cancel" };
        return await ask.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    private bool Matches(StartupItem i) =>
        string.IsNullOrWhiteSpace(Search)
        || i.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || i.Publisher.Contains(Search, StringComparison.OrdinalIgnoreCase)
        || i.Command.Contains(Search, StringComparison.OrdinalIgnoreCase);
}
