using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Cleaner;
using PcWorkbench.Core.Recovery;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Common;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed record JunkFileRow(string Path, string Size);

public sealed record JunkAge(int Days)
{
    public string Text => Days == 1 ? "1 day" : $"{Days} days";
}

public partial class JunkCategoryItem : ObservableObject
{
    public const int MaxFilesShown = 100;

    public JunkCategoryItem(JunkCategory category, bool canRun)
    {
        _base = category;
        Category = category;
        CanRun = canRun;
        _isSelected = canRun && category.SelectedByDefault;
        _status = canRun ? "Not scanned" : "Needs administrator";
    }

    private readonly JunkCategory _base;
    public JunkCategory Category { get; private set; }
    public bool CanRun { get; }
    public string Name => Category.Name;
    public string Description => _age is { } age ? $"{Category.Description} Only files older than {age.Text}." : Category.Description;
    private JunkAge? _age;

    /// <summary>Applies the chosen age. An earlier scan is dropped: it lists files for the old age. False when the age doesn't apply here.</summary>
    public bool SetAge(JunkAge age)
    {
        if (!_base.UsesAge) return false;
        _age = age;
        Category = _base.OlderThan(TimeSpan.FromDays(age.Days));
        OnPropertyChanged(nameof(Description));
        if (CanRun) SetScan(null);
        return true;
    }

    public CategoryScan? Scan { get; private set; }

    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private string _status;
    [ObservableProperty] private string? _warning;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private string _filesHeader = "";

    public ObservableCollection<JunkFileRow> TopFiles { get; } = [];

    public event EventHandler? SelectionChanged;

    partial void OnIsSelectedChanged(bool value) => SelectionChanged?.Invoke(this, EventArgs.Empty);

    public void SetScan(CategoryScan? scan)
    {
        Scan = scan;
        TopFiles.Clear();
        if (scan is null) { Status = "Not scanned"; FilesHeader = ""; return; }

        Status = scan.ItemCount == 0
            ? "Nothing to clean"
            : $"{ByteSize.Format(scan.TotalBytes)} · {scan.ItemCount:N0} {(scan.ItemCount == 1 ? "item" : "items")}";
        foreach (var f in scan.Files.OrderByDescending(f => f.Size).Take(MaxFilesShown))
            TopFiles.Add(new JunkFileRow(f.Path, ByteSize.Format(f.Size)));
        FilesHeader = scan.Category.Kind == JunkKind.RecycleBin
            ? "Everything currently in the Recycle Bin."
            : scan.Files.Count > MaxFilesShown
                ? $"Largest {MaxFilesShown} of {scan.Files.Count:N0} files:"
                : scan.Files.Count == 0 ? "No files found." : "Files:";
    }
}

public sealed record JunkGroupView(string Title, IReadOnlyList<JunkCategoryItem> Items);

public partial class CleanerViewModel : ObservableObject
{
    private readonly IJunkScanner _scanner;
    private bool _loaded;

    public ObservableCollection<JunkGroupView> Groups { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(CleanCommand))]
    [NotifyPropertyChangedFor(nameof(CanChangeAge))]
    private bool _isBusy;

    [ObservableProperty] private string _summary = "Scan to see how much space you can free. Nothing is deleted until you confirm.";
    [ObservableProperty] private string _selectionSummary = "";
    [ObservableProperty] private bool _hasScanned;

    [ObservableProperty] private bool _showResult;
    [ObservableProperty] private string _resultTitle = "";
    [ObservableProperty] private string _resultMessage = "";
    [ObservableProperty] private InfoBarSeverity _resultSeverity = InfoBarSeverity.Success;

    public bool ShowAdminNote { get; } = !Elevation.IsElevated;

    private readonly IRestorePointService _restore;
    private readonly ISettingsStore _settings;

    public CleanerViewModel(IJunkScanner scanner, IRestorePointService restore, ISettingsStore settings)
    {
        _scanner = scanner;
        _restore = restore;
        _settings = settings;
        _restorePointFirst = settings.Current.RestorePointBeforeCleaning;
        _age = Ages.FirstOrDefault(a => a.Days == settings.Current.JunkMinAgeDays) ?? Ages[0];
    }

    public bool CanCreateRestorePoint { get; } = Elevation.IsElevated;
    public string RestorePointTooltip => CanCreateRestorePoint
        ? "Creates a Windows restore point before deleting. It covers Windows settings and programs, not the deleted junk files themselves."
        : "Restart as administrator to create restore points.";

    public IReadOnlyList<JunkAge> Ages { get; } = [new(1), new(7), new(30), new(90)];
    public bool CanChangeAge => !IsBusy;
    [ObservableProperty] private JunkAge _age;

    partial void OnAgeChanged(JunkAge value)
    {
        _settings.Update(s => s.JunkMinAgeDays = value.Days);
        var changed = AllItems.Where(i => i.SetAge(value) && i.CanRun).ToList();
        UpdateSelectionSummary();
        if (HasScanned) _ = ScanItemsAsync(changed);
    }

    [ObservableProperty] private bool _restorePointFirst;
    partial void OnRestorePointFirstChanged(bool value) => _settings.Update(s => s.RestorePointBeforeCleaning = value);

    private IEnumerable<JunkCategoryItem> AllItems => Groups.SelectMany(g => g.Items);

    public void Activate()
    {
        if (_loaded) return;
        _loaded = true;
        bool elevated = Elevation.IsElevated;
        foreach (var group in _scanner.GetCategories().GroupBy(c => c.Group).OrderBy(g => g.Key))
        {
            var items = group.Select(c => new JunkCategoryItem(c, elevated || !c.RequiresAdmin)).ToList();
            foreach (var i in items)
            {
                i.SetAge(Age);
                i.SelectionChanged += (_, _) => UpdateSelectionSummary();
            }
            Groups.Add(new JunkGroupView(GroupTitle(group.Key), items));
        }
        UpdateSelectionSummary();
    }

    private bool CanAct() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task ScanAsync() => ScanItemsAsync(AllItems.Where(i => i.CanRun).ToList());

    private async Task ScanItemsAsync(IReadOnlyList<JunkCategoryItem> items)
    {
        IsBusy = true;
        ShowResult = false;
        try
        {
            var runnable = AllItems.Where(i => i.CanRun).ToList();
            foreach (var item in items)
            {
                Summary = $"Scanning {item.Name}…";
                await ScanItemAsync(item);
            }
            HasScanned = true;
            long total = runnable.Sum(i => i.Scan?.TotalBytes ?? 0);
            long count = runnable.Sum(i => i.Scan?.ItemCount ?? 0);
            Summary = total == 0
                ? "All clean: nothing to remove."
                : $"Found {ByteSize.Format(total)} in {count:N0} items. Tick what you want removed, then press Clean.";
        }
        finally
        {
            IsBusy = false;
            UpdateSelectionSummary();
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task CleanAsync()
    {
        var targets = AllItems.Where(i => i.IsSelected && i.Scan is { ItemCount: > 0 }).ToList();
        if (targets.Count == 0)
        {
            ShowMessage(InfoBarSeverity.Informational, "Nothing selected",
                HasScanned ? "Tick at least one category that has something to clean." : "Run a scan first.");
            return;
        }

        long bytes = targets.Sum(i => i.Scan!.TotalBytes);
        long items = targets.Sum(i => i.Scan!.ItemCount);
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Delete junk files?",
            Content = $"This permanently deletes {ByteSize.Format(bytes)} ({items:N0} items) from {targets.Count} " +
                      $"{(targets.Count == 1 ? "category" : "categories")}:\n\n" +
                      string.Join("\n", targets.Select(t => "•  " + t.Name)) +
                      "\n\nFiles that are in use are skipped. This can't be undone.",
            PrimaryButtonText = "Delete",
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        IsBusy = true;
        ShowResult = false;
        string restoreNote = "";
        if (RestorePointFirst && CanCreateRestorePoint)
        {
            Summary = "Creating a restore point… (this can take a minute)";
            var rp = await Task.Run(() => _restore.Create("PcWorkbench: before junk cleaning"));
            if (rp.IsCovered)
            {
                restoreNote = rp.Status == RestorePointStatus.Created ? " A restore point was created first." : " Covered by today's restore point.";
            }
            else
            {
                IsBusy = false;
                var ask = new Wpf.Ui.Controls.MessageBox
                {
                    Title = "No restore point",
                    Content = rp.Message + "\n\nClean anyway?",
                    PrimaryButtonText = "Clean anyway",
                    CloseButtonText = "Cancel",
                };
                if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary)
                {
                    Summary = "Cancelled. Nothing was deleted.";
                    return;
                }
                IsBusy = true;
            }
        }
        long freed = 0;
        int deleted = 0, skipped = 0;
        try
        {
            foreach (var item in targets)
            {
                Summary = $"Cleaning {item.Name}…";
                item.IsWorking = true;
                try
                {
                    var r = await _scanner.CleanAsync(item.Scan!);
                    freed += r.FreedBytes;
                    deleted += r.DeletedFiles;
                    skipped += r.SkippedFiles;
                }
                finally
                {
                    item.IsWorking = false;
                }
                await ScanItemAsync(item); // show what's left
            }

            ShowMessage(InfoBarSeverity.Success, $"Freed {ByteSize.Format(freed)}",
                $"Deleted {deleted:N0} items." + (skipped > 0 ? $" Skipped {skipped:N0} that were in use or protected." : "") + restoreNote);
            Summary = "Done. Scan again any time.";
        }
        finally
        {
            IsBusy = false;
            UpdateSelectionSummary();
        }
    }

    private async Task ScanItemAsync(JunkCategoryItem item)
    {
        item.IsWorking = true;
        item.Status = "Scanning…";
        try
        {
            item.Warning = _scanner.GetBlockingApp(item.Category) is { } app
                ? $"{app} is running: close it to clean everything."
                : null;
            item.SetScan(await _scanner.ScanAsync(item.Category));
        }
        catch (Exception e)
        {
            item.SetScan(null);
            item.Status = "Couldn't scan";
            item.Warning = e.Message;
        }
        finally
        {
            item.IsWorking = false;
        }
    }

    private void UpdateSelectionSummary()
    {
        if (!HasScanned) { SelectionSummary = ""; return; }
        var selected = AllItems.Where(i => i.IsSelected && i.Scan is not null).ToList();
        SelectionSummary = $"Selected: {ByteSize.Format(selected.Sum(i => i.Scan!.TotalBytes))}";
    }

    private void ShowMessage(InfoBarSeverity severity, string title, string message)
    {
        ResultSeverity = severity;
        ResultTitle = title;
        ResultMessage = message;
        ShowResult = true;
    }

    private static string GroupTitle(JunkGroup g) => g switch
    {
        JunkGroup.Windows => "Windows",
        JunkGroup.System => "Crash data and caches",
        JunkGroup.Browsers => "Browsers",
        _ => "Apps",
    };
}
