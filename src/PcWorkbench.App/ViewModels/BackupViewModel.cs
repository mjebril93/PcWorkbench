using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PcWorkbench.Core.Backup;

namespace PcWorkbench.App.ViewModels;

/// <summary>Settings → Back up and move: one file with settings, mouse profiles and games. Loading it restarts PcWorkbench.</summary>
public partial class BackupViewModel : ObservableObject
{
    private const string Filter = "PcWorkbench backup|*" + SettingsBackup.Extension;

    public static BackupPlaces Places { get; } = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
        ? new(dir, dir, PcWorkbench.Mouse.AppInfo.DataDirectory)
        : new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcWorkbench"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench"), PcWorkbench.Mouse.AppInfo.DataDirectory);

    public static string? Version => typeof(App).Assembly.GetName().Version?.ToString(3);

    /// <summary>What happened to a backup loaded at this start, if any.</summary>
    public static (bool Ok, string Text)? AtStart { get; set; }

    /// <summary>Test copies only: use this file instead of asking for one.</summary>
    private static string? TestFile => Environment.GetEnvironmentVariable("PCWORKBENCH_BACKUP_FILE") is { Length: > 0 } f ? f : null;

    [ObservableProperty] private string? _status = AtStart?.Text;
    [ObservableProperty] private bool _canUndo = SettingsBackup.CanUndo(Places);

    [RelayCommand]
    private void Save()
    {
        string? file = TestFile;
        if (file is null)
        {
            var d = new SaveFileDialog
            {
                Title = "Save a backup", Filter = Filter, FileName = $"PcWorkbench {DateTime.Now:yyyy-MM-dd}{SettingsBackup.Extension}",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            };
            if (d.ShowDialog() != true) return;
            file = d.FileName;
        }
        try
        {
            SettingsBackup.Save(file, Places, Environment.MachineName, Version, DateTime.Now);
            Status = $"Saved to {file}. Copy it to your other PC, or keep it somewhere safe.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = "The backup couldn't be saved. " + e.Message; }
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        string? file = TestFile;
        if (file is null)
        {
            var d = new OpenFileDialog { Title = "Load a backup", Filter = Filter, CheckFileExists = true };
            if (d.ShowDialog() != true) return;
            file = d.FileName;
        }
        try
        {
            var i = await Task.Run(() => SettingsBackup.Read(file));
            static string N(int n, string one) => $"{n} {one}{(n == 1 ? "" : "s")}";
            string from = i.PcName is null ? "" : $" on {i.PcName}";
            if (!await AskAsync("Load this backup?",
                $"Made {i.Created:d MMMM yyyy}{from}. It has your settings, {N(i.Profiles, "mouse profile")}, {N(i.Macros, "macro")} and {N(i.Reports, "game report")}.\n\n" +
                "Your settings here are replaced. Mouse profiles, macros and game reports are added; ones with the same name are replaced. You can undo it afterwards.\n\nPcWorkbench restarts to load it.",
                "Load and restart")) return;
            await Task.Run(() => SettingsBackup.LoadAtNextStart(file, Places));
            Restart();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Status = e.Message; }
    }

    [RelayCommand]
    private async Task UndoAsync()
    {
        if (!await AskAsync("Undo the loaded backup?",
            "Settings, mouse profiles and games go back to how they were just before you loaded it. Changes and game reports since then are lost.\n\nPcWorkbench restarts.", "Undo and restart")) return;
        try
        {
            SettingsBackup.UndoAtNextStart(Places);
            Restart();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Status = "It couldn't be undone. " + e.Message; }
    }

    private static async Task<bool> AskAsync(string title, string text, string yes) =>
        await new Wpf.Ui.Controls.MessageBox { Title = title, Content = text, PrimaryButtonText = yes, CloseButtonText = "Cancel" }.ShowDialogAsync()
            == Wpf.Ui.Controls.MessageBoxResult.Primary;

    /// <summary>The new copy waits for this one to close, then loads the backup before anything else.</summary>
    private void Restart()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, ArgumentList = { App.RestartedArg, "--page", "Settings" } })?.Dispose();
            ((App)Application.Current).ExitApp();
        }
        catch (System.ComponentModel.Win32Exception) { Status = "Close PcWorkbench from the tray and open it again to finish."; }
    }
}
