using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.CommandBar;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Tweaks;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class TweakItem : ObservableObject
{
    private readonly TweaksViewModel _owner;
    private bool _syncing;

    public TweakItem(Tweak tweak, TweaksViewModel owner)
    {
        Tweak = tweak;
        _owner = owner;
    }

    public Tweak Tweak { get; }
    public string Title => Tweak.Title;
    public string Description => Tweak.Description;
    public bool CanChange => !Tweak.NeedsAdmin || Elevation.IsElevated;

    public string? Badge => Tweak.NeedsAdmin && !Elevation.IsElevated ? "Needs administrator"
        : Tweak.Effect switch
        {
            TweakEffect.RestartExplorer => "Restarts Explorer to apply",
            TweakEffect.SignOut => "Applies after you sign out",
            _ => null,
        };

    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private bool _isPartial;
    [ObservableProperty] private string? _error;

    public void Sync(TweakState s)
    {
        _syncing = true;
        IsOn = s.IsOn;
        IsPartial = s.IsPartial && !s.IsOn;
        _syncing = false;
    }

    partial void OnIsOnChanged(bool value)
    {
        if (!_syncing) _owner.Apply(this, value);
    }
}

public sealed class TweakGroup(string name, IEnumerable<TweakItem> items)
{
    public string Name { get; } = name;
    public ObservableCollection<TweakItem> Items { get; } = new(items);
}

public partial class TweaksViewModel : ObservableObject
{
    private readonly TweakEngine _engine;

    public TweaksViewModel(TweakEngine engine)
    {
        _engine = engine;
        foreach (var g in TweakCatalog.All.GroupBy(t => t.Category))
            Groups.Add(new TweakGroup(g.Key, g.Select(t => new TweakItem(t, this))));
    }

    public ObservableCollection<TweakGroup> Groups { get; } = [];
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty] private bool _explorerRestartPending;
    [ObservableProperty] private bool _signOutPending;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    private IEnumerable<TweakItem> AllItems => Groups.SelectMany(g => g.Items);

    public void Activate() => Refresh();

    private void Refresh()
    {
        foreach (var item in AllItems)
        {
            try
            {
                item.Sync(_engine.Read(item.Tweak));
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException)
            {
                item.Error = "Can't read this setting.";
            }
        }
        int on = AllItems.Count(i => i.IsOn);
        Summary = $"{on} of {AllItems.Count()} switched on. Each switch can be turned back off: the original setting is restored exactly.";
    }

    public void Apply(TweakItem item, bool on)
    {
        item.Error = null;
        try
        {
            _engine.Set(item.Tweak, on);
            if (item.Tweak.Effect == TweakEffect.RestartExplorer) ExplorerRestartPending = true;
            if (item.Tweak.Effect == TweakEffect.SignOut) SignOutPending = true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            item.Error = "Windows didn't allow this change" + (item.Tweak.NeedsAdmin ? " (needs administrator rights)." : ".");
        }
        item.Sync(_engine.Read(item.Tweak));
        Summary = $"{AllItems.Count(i => i.IsOn)} of {AllItems.Count()} switched on. Each switch can be turned back off: the original setting is restored exactly.";
    }

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        await Task.Run(SystemActions.RestartExplorer);
        ExplorerRestartPending = false;
    }

    [RelayCommand]
    private async Task UndoAllAsync()
    {
        var mine = AllItems.Where(i => _engine.HasBackup(i.Tweak)).ToList();
        if (mine.Count == 0)
        {
            Show(InfoBarSeverity.Informational, "Nothing to undo", "PcWorkbench hasn't changed any of these settings.");
            return;
        }
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Undo {mine.Count} change{(mine.Count == 1 ? "" : "s")}?",
            Content = "Puts back the original values of everything PcWorkbench switched on here:\n\n" +
                      string.Join("\n", mine.Select(m => "•  " + m.Title)) +
                      "\n\nSettings that were already like this before PcWorkbench stay as they are.",
            PrimaryButtonText = "Undo",
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        foreach (var m in mine)
        {
            if (m.Tweak.NeedsAdmin && !IsElevated) continue;
            Apply(m, false);
        }
        Refresh();
        Show(InfoBarSeverity.Success, "Undone", "The original settings are back." + (ExplorerRestartPending ? " Restart Explorer to see all of them." : ""));
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
