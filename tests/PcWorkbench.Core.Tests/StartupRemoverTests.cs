using Microsoft.Win32;
using PcWorkbench.Core.Install;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.Tests;

/// <summary>Uses throwaway HKCU Run values and a temp "startup folder"; every trace is removed afterwards.</summary>
public sealed class StartupRemoverTests : IDisposable
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";
    private readonly string _name = "PcWorkbenchTest_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcw-startup-" + Guid.NewGuid().ToString("N"));
    private string Backups => Path.Combine(_dir, "backups");
    private string Folder => Path.Combine(_dir, "Startup");

    public StartupRemoverTests() => Directory.CreateDirectory(Folder);

    public void Dispose()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunPath, true)) run?.DeleteValue(_name, false);
        using (var a = Registry.CurrentUser.OpenSubKey(ApprovedRun, true)) a?.DeleteValue(_name, false);
        using (var a = Registry.CurrentUser.OpenSubKey(ApprovedFolder, true)) a?.DeleteValue(_name + ".lnk", false);
        Directory.Delete(_dir, true);
    }

    private StartupRemover Remover() => new(Backups, userStartupFolder: Folder);

    private static StartupEntry RunEntry(string name, string command) =>
        new(name, name, StartupSource.RegistryUser, command, null, null, false);

    [Fact]
    public void A_dead_run_entry_is_saved_removed_and_can_be_put_back_exactly()
    {
        string command = "\"%LOCALAPPDATA%\\NoSuchApp_" + _name + "\\gone.exe\" --tray";
        byte[] disabled = [3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8];
        using (var run = Registry.CurrentUser.CreateSubKey(RunPath, true)) run.SetValue(_name, command, RegistryValueKind.ExpandString);
        using (var a = Registry.CurrentUser.CreateSubKey(ApprovedRun, true)) a.SetValue(_name, disabled, RegistryValueKind.Binary);

        var remover = Remover();
        var entry = RunEntry(_name, command);
        Assert.True(remover.IsDead(entry));
        var saved = remover.Remove(entry);

        using (var run = Registry.CurrentUser.OpenSubKey(RunPath)) Assert.Null(run!.GetValue(_name));
        using (var a = Registry.CurrentUser.OpenSubKey(ApprovedRun)) Assert.Null(a?.GetValue(_name));
        Assert.Single(remover.Removed(), r => r.Name == _name);

        remover.Restore(Assert.Single(Remover().Removed()));   // a fresh remover reads the saved list from disk
        using (var run = Registry.CurrentUser.OpenSubKey(RunPath))
        {
            Assert.Equal(command, run!.GetValue(_name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
            Assert.Equal(RegistryValueKind.ExpandString, run.GetValueKind(_name));
        }
        using (var a = Registry.CurrentUser.OpenSubKey(ApprovedRun)) Assert.Equal(disabled, (byte[])a!.GetValue(_name)!);
        Assert.Empty(remover.Removed());
    }

    [Fact]
    public void An_entry_whose_program_exists_is_never_removed()
    {
        string command = "\"C:\\Windows\\System32\\notepad.exe\" /nothing";
        using (var run = Registry.CurrentUser.CreateSubKey(RunPath, true)) run.SetValue(_name, command);
        var remover = Remover();
        Assert.False(remover.IsDead(RunEntry(_name, command)));
        Assert.Throws<InvalidOperationException>(() => remover.Remove(RunEntry(_name, command)));
        using (var run = Registry.CurrentUser.OpenSubKey(RunPath)) Assert.Equal(command, run!.GetValue(_name));
        Assert.Empty(remover.Removed());
    }

    [Fact]
    public void An_entry_that_is_already_gone_reports_it_and_saves_nothing()
    {
        var remover = Remover();
        Assert.Throws<InvalidOperationException>(() => remover.Remove(RunEntry(_name, "\"C:\\nope\\gone.exe\"")));
        Assert.Empty(remover.Removed());
    }

    [Fact]
    public void A_dead_startup_folder_shortcut_is_kept_in_the_backups_and_restored()
    {
        string lnk = Path.Combine(Folder, _name + ".lnk");
        Shortcuts.Create(lnk, Path.Combine(_dir, "missing", "app.exe"), "test");
        byte[] original = File.ReadAllBytes(lnk);
        var entry = new StartupEntry(_name, _name + ".lnk", StartupSource.FolderUser, "", null, null, true);

        var remover = Remover();
        Assert.True(remover.IsDead(entry));
        var saved = remover.Remove(entry);
        Assert.False(File.Exists(lnk));
        Assert.True(File.Exists(saved.FileCopy));
        Assert.StartsWith(Backups, saved.FileCopy);

        remover.Restore(saved);
        Assert.Equal(original, File.ReadAllBytes(lnk));
        Assert.False(File.Exists(saved.FileCopy));
    }

    [Fact]
    public void A_startup_folder_file_that_still_exists_is_not_dead()
    {
        string file = Path.Combine(Folder, _name + ".cmd");
        File.WriteAllText(file, "@echo off");
        Assert.False(Remover().IsDead(new StartupEntry(_name, _name + ".cmd", StartupSource.FolderUser, file, file, null, true)));
    }

    [Fact]
    public void Forgetting_a_backup_deletes_its_saved_copy()
    {
        string lnk = Path.Combine(Folder, _name + ".lnk");
        Shortcuts.Create(lnk, Path.Combine(_dir, "missing", "app.exe"), "test");
        var remover = Remover();
        var saved = remover.Remove(new StartupEntry(_name, _name + ".lnk", StartupSource.FolderUser, "", null, null, true));
        remover.Forget(saved);
        Assert.False(File.Exists(saved.FileCopy));
        Assert.Empty(remover.Removed());
    }
}
