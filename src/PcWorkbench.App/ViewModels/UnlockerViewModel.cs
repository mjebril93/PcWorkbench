using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Unlocker;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed class LockerItem(FileLocker locker)
{
    public FileLocker Locker { get; } = locker;
    public string Name => Locker.Name;
    public ImageSource? Icon { get; } = FileIcons.Get(locker.ImagePath);
    public bool CanEnd => Locker.Kind != LockerKind.Critical;
    public string Details => $"{(Locker.ImagePath is { } p ? Path.GetFileName(p) : "")}  ·  PID {Locker.Pid}  ·  " + Locker.Kind switch
    {
        LockerKind.Service => $"Windows service ({Locker.ServiceName})",
        LockerKind.Explorer => "File Explorer (desktop and taskbar restart automatically)",
        LockerKind.Critical => "Critical Windows process: can't be ended",
        LockerKind.Console => "Command window",
        _ => "App",
    };
}

public partial class UnlockerViewModel : ObservableObject
{
    private readonly IFileLockFinder _finder;
    private readonly IProcessService _processes;

    public UnlockerViewModel(IProcessService processes)
    {
        _processes = processes;
        _finder = new FileLockFinder(processes.GetImagePath);
    }

    public ObservableCollection<LockerItem> Lockers { get; } = [];
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(DeleteCommand), nameof(DeleteAtRestartCommand), nameof(EndAllCommand))]
    private string _path = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand), nameof(DeleteCommand), nameof(DeleteAtRestartCommand), nameof(EndAllCommand))]
    private bool _isBusy;

    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private bool _isFree;
    [ObservableProperty] private string _resultText = "";
    [ObservableProperty] private bool _showMessage;
    [ObservableProperty] private string _messageTitle = "";
    [ObservableProperty] private string _messageText = "";
    [ObservableProperty] private InfoBarSeverity _messageSeverity;

    private bool HasPath() => !IsBusy && !string.IsNullOrWhiteSpace(Path);
    private bool HasLockers() => !IsBusy && Lockers.Any(l => l.CanEnd);

    [RelayCommand]
    private void PickFile()
    {
        var d = new OpenFileDialog { Title = "Choose the file that won't delete or move", CheckFileExists = true };
        if (d.ShowDialog() == true) _ = CheckPathAsync(d.FileName);
    }

    [RelayCommand]
    private void PickFolder()
    {
        var d = new OpenFolderDialog { Title = "Choose the folder that won't delete or move" };
        if (d.ShowDialog() == true) _ = CheckPathAsync(d.FolderName);
    }

    /// <summary>Entry point for drag-and-drop and "Unlock with PcWorkbench" in Explorer.</summary>
    public async Task CheckPathAsync(string path)
    {
        Path = path.Trim().Trim('"');
        await CheckAsync();
    }

    [RelayCommand(CanExecute = nameof(HasPath))]
    private async Task CheckAsync()
    {
        IsBusy = true;
        ShowMessage = false;
        try
        {
            string target = Path.Trim().Trim('"');
            var scan = await Task.Run(() => _finder.Find(target));
            Path = scan.Path;
            Lockers.Clear();
            foreach (var l in scan.Lockers.Where(l => l.Pid != Environment.ProcessId)) Lockers.Add(new LockerItem(l));
            bool selfOnly = scan.Lockers.Count > 0 && Lockers.Count == 0;

            IsFree = Lockers.Count == 0;
            string what = scan.IsFolder ? $"this folder ({scan.FilesChecked:N0} files checked{(scan.Truncated ? ", stopped at the limit" : "")})" : "this file";
            ResultText = IsFree
                ? (selfOnly ? $"Only PcWorkbench has {what} open. Close the page that's using it." :
                   $"Nothing has {what} open. You can delete, move or rename it now. If Windows still refuses, it's a permissions problem, not a lock.")
                : $"{Lockers.Count} {(Lockers.Count == 1 ? "program has" : "programs have")} {what} open. Close {(Lockers.Count == 1 ? "it" : "them")} normally if you can, so nothing unsaved is lost; otherwise end {(Lockers.Count == 1 ? "it" : "them")} here.";
            HasResult = true;
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            HasResult = false;
            Show(InfoBarSeverity.Error, "Couldn't check it", e.Message);
        }
        finally
        {
            IsBusy = false;
            EndAllCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private async Task EndAsync(LockerItem item)
    {
        if (!await Confirm($"End {item.Name}?",
                $"PID {item.Locker.Pid}. Anything unsaved in it will be lost." + ServiceWarning([item]), "End task")) return;
        IsBusy = true;
        try
        {
            var outcome = await Task.Run(() => EndOne(item));
            if (outcome.Result is not (EndResult.Ended or EndResult.NotRunning))
                Show(InfoBarSeverity.Error, $"Couldn't end {item.Name}", outcome.Message);
        }
        finally
        {
            IsBusy = false;
        }
        await CheckAsync();
    }

    [RelayCommand(CanExecute = nameof(HasLockers))]
    private async Task EndAllAsync()
    {
        var targets = Lockers.Where(l => l.CanEnd).ToList();
        if (!await Confirm($"End {targets.Count} {(targets.Count == 1 ? "program" : "programs")}?",
                string.Join("\n", targets.Select(t => "•  " + t.Name)) + "\n\nAnything unsaved in them will be lost." + ServiceWarning(targets),
                "End all")) return;
        IsBusy = true;
        var errors = new List<string>();
        try
        {
            foreach (var t in targets)
            {
                var o = await Task.Run(() => EndOne(t));
                if (o.Result is not (EndResult.Ended or EndResult.NotRunning)) errors.Add(o.Message);
            }
        }
        finally
        {
            IsBusy = false;
        }
        await CheckAsync();
        if (errors.Count > 0) Show(InfoBarSeverity.Error, "Some programs couldn't be ended", string.Join(" ", errors));
    }

    private EndOutcome EndOne(LockerItem item)
    {
        var outcome = _processes.End(item.Locker.Pid, item.Locker.CreateTime, item.Locker.Name, tree: false);
        if (item.Locker.Kind == LockerKind.Explorer && outcome.Result == EndResult.Ended)
        {
            // Bring the desktop and taskbar back if Windows doesn't do it by itself.
            Thread.Sleep(2500);
            int session = Process.GetCurrentProcess().SessionId;
            if (!Process.GetProcessesByName("explorer").Any(p => p.SessionId == session))
                Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        return outcome;
    }

    private static string ServiceWarning(IEnumerable<LockerItem> items) =>
        items.Any(i => i.Locker.Kind == LockerKind.Service)
            ? "\n\nSome of these are Windows services. Ending them can make parts of Windows stop working until you restart."
            : "";

    [RelayCommand(CanExecute = nameof(HasPath))]
    private async Task DeleteAsync()
    {
        string target = Path;
        if (!await Confirm("Move to Recycle Bin?", $"{target}\n\nYou can restore it from the Recycle Bin.", "Delete")) return;
        IsBusy = true;
        string? error;
        try { error = await Task.Run(() => FileActions.Recycle(target)); }
        finally { IsBusy = false; }

        if (error is null)
        {
            HasResult = false;
            Lockers.Clear();
            Show(InfoBarSeverity.Success, "Moved to the Recycle Bin", target);
        }
        else
        {
            Show(InfoBarSeverity.Error, "Couldn't delete it", error + " Check again, or use Delete at restart.");
            await CheckAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(HasPath))]
    private async Task DeleteAtRestartAsync()
    {
        string target = Path;
        if (!await Confirm("Delete at next restart?",
                $"{target}\n\nWindows deletes it permanently while restarting, before any program can open it. This doesn't go to the Recycle Bin.",
                "Schedule delete")) return;
        string? error = await Task.Run(() => FileActions.DeleteAtRestart(target));
        Show(error is null ? InfoBarSeverity.Success : InfoBarSeverity.Error,
            error is null ? "It will be deleted when you restart" : "Couldn't schedule it",
            error ?? target);
    }

    [RelayCommand]
    private void OpenLocation()
    {
        if (File.Exists(Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Path}\"") { UseShellExecute = true });
        else if (Directory.Exists(Path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Path}\"") { UseShellExecute = true });
    }

    private static async Task<bool> Confirm(string title, string text, string action)
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = text,
            PrimaryButtonText = action,
            PrimaryButtonAppearance = ControlAppearance.Danger,
            CloseButtonText = "Cancel",
        };
        return await box.ShowDialogAsync() == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    private void Show(InfoBarSeverity severity, string title, string text)
    {
        MessageSeverity = severity;
        MessageTitle = title;
        MessageText = text;
        ShowMessage = true;
    }
}
