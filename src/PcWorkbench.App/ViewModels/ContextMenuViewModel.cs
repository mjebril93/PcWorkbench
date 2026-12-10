using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security;
using System.Windows.Data;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class MenuEntryItem : ObservableObject
{
    private readonly ContextMenuViewModel _owner;
    private bool _syncing;

    public MenuEntryItem(ContextMenuEntry entry, ContextMenuViewModel owner, bool elevated)
    {
        Entry = entry;
        _owner = owner;
        _enabled = entry.Enabled;
        CanChange = !ContextMenuManager.NeedsAdmin(entry) || elevated;
        Icon = entry.FilePath is { } f && !entry.FileMissing ? FileIcons.Get(f) : null;
    }

    public ContextMenuEntry Entry { get; private set; }
    public string Name => Entry.Name;
    public ImageSource? Icon { get; }
    public bool CanChange { get; }
    public string Details => string.Join("  ·  ", new[]
    {
        string.Join(", ", Entry.Locations),
        Entry.Publisher,
        Entry.Kind == MenuEntryKind.ShellExtension ? "Shell extension" : "Command",
        Entry.IsWindows ? "Windows" : null,
    }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string? Warning => Entry.FileMissing ? $"Points to a missing file ({Entry.FilePath}): probably left over from an uninstalled app." : null;
    public string? Tooltip => !CanChange ? "Restart as administrator to change this entry (it applies to all users)."
        : Entry.Kind == MenuEntryKind.ShellExtension ? "Switching this off hides it everywhere it appears." : null;

    [ObservableProperty] private bool _enabled;

    partial void OnEnabledChanged(bool value)
    {
        if (_syncing) return;
        if (!_owner.TrySet(Entry, value))
        {
            _syncing = true;
            Enabled = !value;
            _syncing = false;
        }
        else
        {
            Entry = Entry with { Enabled = value };
        }
    }
}

public partial class ContextMenuViewModel : ObservableObject
{
    private readonly ContextMenuManager _manager;
    private bool _loaded;

    public ContextMenuViewModel(ContextMenuManager manager)
    {
        _manager = manager;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => o is MenuEntryItem m
            && (ShowWindowsEntries || !m.Entry.IsWindows)
            && (string.IsNullOrWhiteSpace(Search) || m.Name.Contains(Search, StringComparison.OrdinalIgnoreCase)
                || (m.Entry.Publisher?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false));
    }

    public ObservableCollection<MenuEntryItem> Items { get; } = [];
    public ICollectionView View { get; }
    public bool ShowAdminNote { get; } = !Elevation.IsElevated;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _showWindowsEntries;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    partial void OnSearchChanged(string value) => View.Refresh();
    partial void OnShowWindowsEntriesChanged(bool value) => View.Refresh();

    public async Task ActivateAsync()
    {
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
            var entries = await Task.Run(_manager.GetEntries);
            bool elevated = Elevation.IsElevated;
            Items.Clear();
            foreach (var e in entries) Items.Add(new MenuEntryItem(e, this, elevated));
            int apps = entries.Count(e => !e.IsWindows);
            int off = entries.Count(e => !e.Enabled);
            int missing = entries.Count(e => e.FileMissing);
            Summary = $"{apps} entries added by apps, {entries.Count - apps} by Windows  ·  {off} switched off" +
                      (missing > 0 ? $"  ·  {missing} pointing to missing files" : "");
        }
        finally
        {
            IsLoading = false;
        }
    }

    public bool TrySet(ContextMenuEntry entry, bool enabled)
    {
        try
        {
            _manager.SetEnabled(entry, enabled);
            ShowMessage = false;
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException or InvalidOperationException or System.IO.IOException)
        {
            MessageSeverity = InfoBarSeverity.Error;
            MessageTitle = $"Couldn't change \"{entry.Name}\"";
            MessageText = e is UnauthorizedAccessException or SecurityException
                ? "Windows denied access. Restart PcWorkbench as administrator to change entries for all users."
                : e.Message;
            ShowMessage = true;
            return false;
        }
    }
}
