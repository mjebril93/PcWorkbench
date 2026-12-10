using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Recovery;
using PcWorkbench.Core.RegistryCleaner;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public partial class RegCategoryItem : ObservableObject
{
    private const int MaxShown = 200;

    public RegCategoryItem(IssueCategory category, IReadOnlyList<RegistryIssue> issues, int needAdmin)
    {
        Category = category;
        Issues = issues;
        Name = IssueCategories.Name(category);
        Explain = IssueCategories.Explain(category);
        Shown = issues.Take(MaxShown).ToList();
        CountText = issues.Count == 0 ? (needAdmin > 0 ? "Needs administrator" : "Nothing found") : $"{issues.Count:N0} found";
        More = issues.Count > MaxShown ? $"…and {issues.Count - MaxShown:N0} more" : null;
        AdminNote = needAdmin > 0 ? $"{needAdmin:N0} more for all users need administrator rights." : null;
        _isSelected = issues.Count > 0;
    }

    public IssueCategory Category { get; }
    public IReadOnlyList<RegistryIssue> Issues { get; }
    public IReadOnlyList<RegistryIssue> Shown { get; }
    public string Name { get; }
    public string Explain { get; }
    public string CountText { get; }
    public string? More { get; }
    public string? AdminNote { get; }
    public bool HasIssues => Issues.Count > 0;
    [ObservableProperty] private bool _isSelected;
}

public partial class RegistryCleanerViewModel : ObservableObject
{
    private readonly IRegistryScanner _scanner = new RegistryScanner();
    private readonly RegistryFixer _fixer = new();
    private readonly IRestorePointService _restore;

    public RegistryCleanerViewModel(IRestorePointService restore)
    {
        _restore = restore;
        LoadBackups();
    }

    public ObservableCollection<RegCategoryItem> Categories { get; } = [];
    public ObservableCollection<BackupInfo> Backups { get; } = [];
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ScanCommand), nameof(FixCommand), nameof(UndoCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _summary = "Scan for entries that point to programs and files that no longer exist. Nothing changes until you confirm, and every fix can be undone.";
    [ObservableProperty] private bool _hasScanned;
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;
    [ObservableProperty] private string? _lastBackup;

    private bool NotBusy() => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task ScanAsync()
    {
        IsBusy = true;
        ShowMessage = false;
        try
        {
            var all = await Task.Run(() => _scanner.Scan());
            Categories.Clear();
            foreach (var cat in Enum.GetValues<IssueCategory>())
            {
                var inCat = all.Where(i => i.Category == cat).ToList();
                var fixable = inCat.Where(i => IsElevated || !i.NeedsAdmin).ToList();
                Categories.Add(new RegCategoryItem(cat, fixable, inCat.Count - fixable.Count));
            }
            int total = Categories.Sum(c => c.Issues.Count);
            Summary = total == 0 ? "No broken entries found." : $"Found {total:N0} broken entries. Tick what you want removed, then press Fix.";
            HasScanned = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task FixAsync()
    {
        var issues = Categories.Where(c => c.IsSelected).SelectMany(c => c.Issues).ToList();
        if (issues.Count == 0)
        {
            Show(InfoBarSeverity.Informational, "Nothing selected", HasScanned ? "Tick at least one category with entries in it." : "Run a scan first.");
            return;
        }

        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Remove {issues.Count:N0} registry entries?",
            Content = string.Join("\n", Categories.Where(c => c.IsSelected && c.HasIssues).Select(c => $"•  {c.Name}: {c.Issues.Count:N0}")) +
                      "\n\nA backup is saved first, so you can undo this here or by double-clicking the .reg file." +
                      (IsElevated ? " A restore point is created too." : ""),
            PrimaryButtonText = "Fix",
            PrimaryButtonAppearance = ControlAppearance.Primary,
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        IsBusy = true;
        try
        {
            string restoreNote = "";
            if (IsElevated)
            {
                Summary = "Creating a restore point… (this can take a minute)";
                var rp = await Task.Run(() => _restore.Create("PcWorkbench: before registry cleaning"));
                restoreNote = rp.IsCovered ? (rp.Status == RestorePointStatus.Created ? " Restore point created." : " Covered by today's restore point.") : $" No restore point: {rp.Message}";
            }
            Summary = "Backing up and removing entries…";
            var result = await Task.Run(() => _fixer.Fix(issues));
            LastBackup = result.BackupPath;
            Show(result.Failed == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                $"Removed {result.Fixed:N0} entries",
                (result.Failed > 0 ? $"{result.Failed} couldn't be removed: {string.Join("; ", result.Errors.Take(3))}. " : "") +
                $"Backup saved; undo it below if anything misbehaves.{restoreNote}");
            LoadBackups();
        }
        finally
        {
            IsBusy = false;
        }
        await ScanAsync();
        ShowMessage = true;
    }

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task UndoAsync(BackupInfo backup)
    {
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Undo this registry fix?",
            Content = $"Puts back the {backup.Count:N0} entries removed on {backup.Created:g}.",
            PrimaryButtonText = "Undo",
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;

        IsBusy = true;
        try
        {
            var (restored, errors) = await Task.Run(() => _fixer.Undo(backup.Path));
            Show(errors.Count == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning,
                $"Restored {restored:N0} entries",
                errors.Count == 0 ? "Everything from that backup is back." : string.Join("; ", errors.Take(3)));
            LoadBackups();
        }
        finally
        {
            IsBusy = false;
        }
        if (HasScanned) { await ScanAsync(); ShowMessage = true; }
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        Directory.CreateDirectory(_fixer.BackupFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_fixer.BackupFolder}\"") { UseShellExecute = true });
    }

    private void LoadBackups()
    {
        Backups.Clear();
        foreach (var b in _fixer.ListBackups()) Backups.Add(b);
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
