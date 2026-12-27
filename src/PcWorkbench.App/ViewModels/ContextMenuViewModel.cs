using System.Collections.ObjectModel;
using System.IO;
using System.Security;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.CommandBar;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Tweaks;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

/// <summary>A place button on a row: "Folders".</summary>
public sealed partial class MenuSpotItem(MenuSpot spot, MenuRowItem row) : ObservableObject
{
    public MenuSpot Spot => spot;
    public string Label => spot.Label;
    public string Spoken => $"{row.Name}: {spot.Label}";
    public bool CanChange => row.CanChange;
    public bool IsOn => spot.Entries.Any(row.Owner.IsOn);

    [RelayCommand]
    private void Toggle() => row.Owner.Set(row.Row.ToSwitch(spot, !IsOn), !IsOn, row.Name);

    public void Refresh() => OnPropertyChanged(nameof(IsOn));
}

/// <summary>One line of the right-click menu.</summary>
public sealed partial class MenuRowItem : ObservableObject
{
    public MenuRowItem(MenuRow row, ContextMenuViewModel owner)
    {
        (Row, Owner) = (row, owner);
        CanChange = Elevation.IsElevated || !row.Entries.Any(ContextMenuManager.NeedsAdmin);
        Spots = row.PerPlace ? row.Spots.Select(s => new MenuSpotItem(s, this)).ToList() : [];
    }

    public MenuRow Row { get; }
    public ContextMenuViewModel Owner { get; }
    public string Name => Row.Name;
    public string? Details => string.Join("  ·  ", new[]
    {
        Row.Explanation,
        Row.PerPlace ? null : Row.Spots[0].Label,
        Row.ShiftOnly ? "Only when you hold Shift" : null,
    }.Where(s => s is not null)) is { Length: > 0 } d ? d : null;
    public string? Miss => Row.Miss is { } m ? "Better left on. " + m : null;
    public IReadOnlyList<MenuSpotItem> Spots { get; }
    public bool HasSpots => Spots.Count > 0;
    public bool CanChange { get; }
    public string? Tooltip => CanChange ? null : "Restart as administrator to change this (it applies to everyone on this PC).";

    public bool IsOn
    {
        get => Row.Entries.Any(Owner.IsOn);
        set => Owner.SetAll(Row.Entries.ToList(), value, Name);
    }

    [ObservableProperty] private bool _isShown = true;

    public bool Matches(MenuFilter filter, string search, string app) =>
        (filter.Place is not { } p || Row.Spots.Any(s => s.Places.Contains(p))) && (!filter.HiddenOnly || Row.Entries.Any(e => !Owner.IsOn(e)))
        && (search.Length == 0 || new[] { Name, app, Row.Explanation }.Concat(Row.Entries.SelectMany(e => new[] { e.Name, e.Publisher }))
            .Any(t => t?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true));

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsOn));
        foreach (var s in Spots) s.Refresh();
    }
}

public sealed partial class MenuAppItem : ObservableObject
{
    public MenuAppItem(MenuApp app, ContextMenuViewModel owner)
    {
        App = app;
        _owner = owner;
        Rows = app.Rows.Select(r => new MenuRowItem(r, owner)).ToList();
        Icon = FileIcons.Get(Program(app));
    }

    /// <summary>The program whose icon to show. Add-ons are a .dll without one, so look for the app's program next to it.</summary>
    private static string? Program(MenuApp app)
    {
        if (app.IconFile is not { } f || !File.Exists(f)) return null;
        if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return f;
        string exe = app.Name.Replace(" ", "") + ".exe";
        string? folder = Path.GetDirectoryName(f);
        return new[] { folder, Path.GetDirectoryName(folder) }.OfType<string>().Select(d => Path.Combine(d, exe)).FirstOrDefault(File.Exists);
    }

    private readonly ContextMenuViewModel _owner;
    public MenuApp App { get; }
    public string Name => App.Name;
    public ImageSource? Icon { get; }
    public IReadOnlyList<MenuRowItem> Rows { get; }
    /// <summary>With a single row, that row's own switch is enough.</summary>
    public bool HasSwitch => Rows.Count > 1;
    /// <summary>"WizTree" with only "WizTree" in it needs no title.</summary>
    public bool HasTitle => HasSwitch || !Rows[0].Name.Equals(Name, StringComparison.CurrentCultureIgnoreCase);
    public bool CanChange => Rows.All(r => r.CanChange);
    public string? Tooltip => CanChange ? "Show or hide everything from this app" : Rows.First(r => !r.CanChange).Tooltip;
    public string SwitchName => $"Everything from {Name}";

    public bool IsOn
    {
        get => Rows.Any(r => r.IsOn);
        set => _owner.SetAll(Rows.SelectMany(r => r.Row.Entries).ToList(), value, Name);
    }

    [ObservableProperty] private bool _isShown = true;

    public void Refresh()
    {
        OnPropertyChanged(nameof(IsOn));
        foreach (var r in Rows) r.Refresh();
    }
}

public sealed partial class MenuFilter(string name, MenuPlace? place = null, bool hiddenOnly = false) : ObservableObject
{
    public string Name => name;
    public MenuPlace? Place => place;
    public bool HiddenOnly => hiddenOnly;
    [ObservableProperty] private bool _isSelected;
}

/// <summary>What appears when you right-click in Explorer, one card per app. Switching off only hides an entry.</summary>
public partial class ContextMenuViewModel : ObservableObject
{
    private readonly ContextMenuManager _manager;
    private readonly TweakEngine _tweaks;
    private static readonly Tweak ClassicMenu = TweakCatalog.All.First(t => t.Id == "classic-menu");
    private readonly Dictionary<string, bool> _on = [];
    /// <summary>What was showing before a whole row or app was hidden, so switching it on brings back just that.</summary>
    private readonly HashSet<string> _hiddenTogether = [];
    private List<MenuAppItem> _all = [];
    private bool _loaded;

    public ContextMenuViewModel(ContextMenuManager manager, TweakEngine tweaks)
    {
        _manager = manager;
        _tweaks = tweaks;
        Filters[0].IsSelected = true;
        _filter = Filters[0];
    }

    public IReadOnlyList<MenuFilter> Filters { get; } =
    [
        new("All"), new("Files", MenuPlace.Files), new("Folders", MenuPlace.Folders), new("Empty space", MenuPlace.EmptySpace), new("Drives", MenuPlace.Drives), new("Hidden", hiddenOnly: true),
    ];
    private MenuFilter _filter;

    public ObservableCollection<MenuAppItem> Apps { get; } = [];
    public ObservableCollection<MenuAppItem> Leftovers { get; } = [];
    public ObservableCollection<MenuRowItem> WindowsRows { get; } = [];
    public bool ShowAdminNote { get; } = !Elevation.IsElevated;
    public bool IsWindows11 { get; } = Environment.OSVersion.Version.Build >= 22000;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _hasLeftovers;
    [ObservableProperty] private bool _hasWindows;
    [ObservableProperty] private bool _nothingFound;
    [ObservableProperty] private bool _windowsOpen;
    [ObservableProperty] private string _windowsTitle = "From Windows";
    [ObservableProperty] private string? _filterNote;
    [ObservableProperty] private bool _restartPending;
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    partial void OnSearchChanged(string value) => ApplyFilter();

    // ---- the menu's style (the same switch as in Privacy & tweaks)

    public bool IsClassic
    {
        get { try { return _tweaks.Read(ClassicMenu).IsOn; } catch (Exception e) when (e is UnauthorizedAccessException or SecurityException) { return false; } }
        set
        {
            if (value == IsClassic) return;
            try
            {
                _tweaks.Set(ClassicMenu, value);
                RestartPending = !RestartPending;   // switching back before a restart leaves nothing to apply
            }
            catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or IOException) { Fail("the menu style", e); }
            ShowStyle();
        }
    }

    public string StyleNote => IsClassic
        ? "Right-click shows everything below straight away."
        : "Windows 11 shows its short menu first. Everything below is under \"Show more options\".";

    private void ShowStyle()
    {
        OnPropertyChanged(nameof(IsClassic));
        OnPropertyChanged(nameof(StyleNote));
    }

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Restart Explorer?", Content = "The taskbar and all File Explorer windows close and reopen. Your apps keep running.",
            PrimaryButtonText = "Restart", CloseButtonText = "Cancel",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        await Task.Run(SystemActions.RestartExplorer);
        RestartPending = false;
    }

    // ---- entries

    public async Task ActivateAsync()
    {
        ShowStyle();   // may have been changed in Privacy & tweaks
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var (entries, apps) = await Task.Run(() =>
            {
                var e = _manager.GetEntries();
                return (e, MenuOverview.Build(e));
            });
            _on.Clear();
            foreach (var e in entries) _on[e.Id] = e.Enabled;
            _all = apps.Select(a => new MenuAppItem(a, this)).ToList();
            Fill(Apps, _all.Where(a => a.App.Section == MenuSection.Apps));
            Fill(Leftovers, _all.Where(a => a.App.Section == MenuSection.Leftovers));
            Fill(WindowsRows, _all.Where(a => a.App.Section == MenuSection.Windows).SelectMany(a => a.Rows));
            Summarize();
            ApplyFilter();
        }
        finally { IsLoading = false; }
    }

    private static void Fill<T>(ObservableCollection<T> list, IEnumerable<T> items)
    {
        list.Clear();
        foreach (var i in items) list.Add(i);
    }

    private void Summarize()
    {
        var rows = _all.Where(a => a.App.Section != MenuSection.Windows).SelectMany(a => a.Rows).ToList();
        int hidden = _all.SelectMany(a => a.Rows).Count(r => !r.IsOn);
        Summary = $"{rows.Count} {(rows.Count == 1 ? "entry" : "entries")} from {Apps.Count + Leftovers.Count} {(Apps.Count + Leftovers.Count == 1 ? "app" : "apps")}, {hidden} hidden. Hiding never deletes anything.";
    }

    [RelayCommand]
    private void SelectFilter(MenuFilter filter)
    {
        _filter = filter;
        foreach (var f in Filters) f.IsSelected = f == filter;
        ApplyFilter();
    }

    /// <summary>Only runs when the filter or search changes, so a row doesn't vanish under the pointer when it's switched.</summary>
    private void ApplyFilter()
    {
        string search = Search.Trim();
        foreach (var a in _all)
        {
            foreach (var r in a.Rows) r.IsShown = r.Matches(_filter, search, a.Name);
            a.IsShown = a.Rows.Any(r => r.IsShown);
        }
        int windows = WindowsRows.Count(r => r.IsShown);
        HasWindows = windows > 0;
        HasLeftovers = Leftovers.Any(a => a.IsShown);
        WindowsTitle = $"From Windows ({windows})";
        if (search.Length > 0 || _filter.HiddenOnly) WindowsOpen = windows > 0;
        NothingFound = _loaded && !IsLoading && _all.Count > 0 && !_all.Any(a => a.IsShown);
        FilterNote = _filter.HiddenOnly ? "Everything that's hidden, at least in some places." : _filter.Place switch
        {
            MenuPlace.Files => "What you can get when you right-click a file.",
            MenuPlace.Folders => "What you can get when you right-click a folder.",
            MenuPlace.EmptySpace => "What you can get when you right-click an empty spot in a folder or on the desktop.",
            MenuPlace.Drives => "What you can get when you right-click a drive in This PC.",
            _ => null,
        };
    }

    public bool IsOn(ContextMenuEntry entry) => _on.GetValueOrDefault(entry.Id, entry.Enabled);

    /// <summary>A whole row or app. Showing it again brings back the places it was in before.</summary>
    public void SetAll(IReadOnlyList<ContextMenuEntry> entries, bool on, string name)
    {
        if (!on)
        {
            var showing = entries.Where(IsOn).ToList();
            foreach (var e in entries) _hiddenTogether.Remove(e.Id);
            foreach (var e in showing) _hiddenTogether.Add(e.Id);
            Set(showing, false, name);
            return;
        }
        var before = entries.Where(e => _hiddenTogether.Contains(e.Id)).ToList();
        Set(before.Count > 0 ? before : entries, true, name);
    }

    public void Set(IReadOnlyList<ContextMenuEntry> entries, bool on, string name)
    {
        ShowMessage = false;
        try
        {
            foreach (var e in entries.Where(e => IsOn(e) != on))
            {
                _manager.SetEnabled(e, on);
                _on[e.Id] = on;
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or InvalidOperationException or IOException) { Fail($"\"{name}\"", e); }
        foreach (var a in _all) a.Refresh();
        Summarize();
    }

    private void Fail(string what, Exception e)
    {
        MessageSeverity = InfoBarSeverity.Error;
        MessageTitle = $"Couldn't change {what}";
        MessageText = e is UnauthorizedAccessException or SecurityException ? "Windows denied access. Restart PcWorkbench as administrator and try again." : e.Message;
        ShowMessage = true;
    }
}
