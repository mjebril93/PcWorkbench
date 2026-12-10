using Microsoft.Win32;
using PcWorkbench.Core.Install;

namespace PcWorkbench.Core.Tests;

/// <summary>Installs into temp folders and a scratch registry key: the real Start menu, desktop and Apps list are never touched.</summary>
public sealed class InstallerTests : IDisposable
{
    private const string Key = @"Software\PcWorkbenchTests\Install\Uninstall\PcWorkbench";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pcwb-install-" + Guid.NewGuid().ToString("N"));
    private readonly SelfInstaller _installer;
    private readonly string _source;

    public InstallerTests()
    {
        _installer = new SelfInstaller(new InstallLocations(
            Path.Combine(_root, "Programs", "PcWorkbench"), Path.Combine(_root, "StartMenu"), Path.Combine(_root, "Desktop"), Key));
        Directory.CreateDirectory(Path.Combine(_root, "Downloads"));
        _source = Path.Combine(_root, "Downloads", "PcWorkbench.exe");
        File.WriteAllBytes(_source, [0x4D, 0x5A, 1, 2, 3]); // stand-in for the real exe
        Directory.CreateDirectory(Path.Combine(_root, "Desktop"));
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(@"Software\PcWorkbenchTests\Install", false);
        try { Registry.CurrentUser.DeleteSubKey(@"Software\PcWorkbenchTests", false); } catch (InvalidOperationException) { }
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static string TargetOf(string lnk)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        return (string)shell.CreateShortcut(lnk).TargetPath;
    }

    [Fact]
    public void Install_copies_exe_creates_shortcuts_and_registers()
    {
        Assert.False(_installer.IsInstalled);
        string exe = _installer.Install(_source, "1.2.3", desktopShortcut: true);

        Assert.True(File.Exists(exe));
        Assert.Equal(File.ReadAllBytes(_source), File.ReadAllBytes(exe));
        Assert.True(_installer.IsInstalled);
        Assert.Equal("1.2.3", _installer.InstalledVersion);

        // Shortcuts point at the installed copy.
        Assert.Equal(exe, TargetOf(_installer.Locations.StartMenuShortcut), ignoreCase: true);
        Assert.Equal(exe, TargetOf(_installer.Locations.DesktopShortcut), ignoreCase: true);

        using var key = Registry.CurrentUser.OpenSubKey(Key)!;
        Assert.Equal($"\"{exe}\" --uninstall", key.GetValue("UninstallString"));
        Assert.Equal("PcWorkbench", key.GetValue("DisplayName"));
    }

    [Fact]
    public void Reinstall_without_desktop_shortcut_removes_it_and_updates_version()
    {
        _installer.Install(_source, "1.0.0", desktopShortcut: true);
        File.WriteAllBytes(_source, [0x4D, 0x5A, 9, 9]); // newer build
        _installer.Install(_source, "1.1.0", desktopShortcut: false);
        Assert.False(File.Exists(_installer.Locations.DesktopShortcut));
        Assert.Equal("1.1.0", _installer.InstalledVersion);
        Assert.Equal([0x4D, 0x5A, 9, 9], File.ReadAllBytes(_installer.Locations.ExePath));
    }

    [Fact]
    public void Uninstall_removes_shortcuts_entry_and_optionally_data()
    {
        _installer.Install(_source, "1.0.0", desktopShortcut: true);
        string data = Path.Combine(_root, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), "{}");

        _installer.Uninstall(removeData: true, [data], deleteProgramFolderAfterExit: false);

        Assert.False(File.Exists(_installer.Locations.StartMenuShortcut));
        Assert.False(File.Exists(_installer.Locations.DesktopShortcut));
        Assert.Null(Registry.CurrentUser.OpenSubKey(Key));
        Assert.False(Directory.Exists(data));
        Assert.False(_installer.IsInstalled);
    }

    [Fact]
    public void Uninstall_keeps_data_when_asked()
    {
        _installer.Install(_source, "1.0.0", desktopShortcut: false);
        string data = Path.Combine(_root, "Data");
        Directory.CreateDirectory(data);
        _installer.Uninstall(removeData: false, [data], deleteProgramFolderAfterExit: false);
        Assert.True(Directory.Exists(data));
    }

    [Fact]
    public void Recognises_running_from_install_folder()
    {
        Assert.True(_installer.IsRunningFromInstallFolder(_installer.Locations.ExePath));
        Assert.False(_installer.IsRunningFromInstallFolder(_source));
        Assert.False(_installer.IsRunningFromInstallFolder(null));
    }
}
