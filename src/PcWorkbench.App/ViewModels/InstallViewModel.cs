using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Install;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.SystemInfo;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

/// <summary>"About & install" in Settings, and the --uninstall command that Settings → Apps runs.</summary>
public partial class InstallViewModel : ObservableObject
{
    private readonly SelfInstaller _installer;
    private readonly IAutoStart _autoStart;
    private readonly ExplorerMenu _menu;

    public InstallViewModel(SelfInstaller installer, IAutoStart autoStart, ExplorerMenu menu)
    {
        _installer = installer;
        _autoStart = autoStart;
        _menu = menu;
        Refresh();
    }

    public static string Version { get; } =
        (Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0")
        .Split('+')[0];

    public string VersionText => $"PcWorkbench {Version}";

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _canInstall;
    [ObservableProperty] private string _installButtonText = "Install on this PC";
    [ObservableProperty] private bool _desktopShortcut = true;
    [ObservableProperty] private bool _isInstalled;

    public void Refresh()
    {
        string? exe = Environment.ProcessPath;
        bool running = _installer.IsRunningFromInstallFolder(exe);
        IsInstalled = _installer.IsInstalled;
        bool isDotnetHost = exe is not null && Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        CanInstall = !running && !isDotnetHost;
        InstallButtonText = IsInstalled ? "Update the installed copy" : "Install on this PC";
        Status = running
            ? $"Installed in {_installer.Locations.ProgramDir}. Remove it from Settings → Apps, like any app."
            : IsInstalled
                ? $"Version {_installer.InstalledVersion} is installed in {_installer.Locations.ProgramDir}. You're running a copy from {Path.GetDirectoryName(exe)}."
                : "Running without installing. Install to get a Start menu entry and an uninstaller in Settings → Apps (no admin needed, nothing machine-wide).";
    }

    [RelayCommand]
    private async Task InstallAsync()
    {
        if (Environment.ProcessPath is not { } source) return;
        string installed;
        try
        {
            installed = await Task.Run(() => _installer.Install(source, Version, DesktopShortcut));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "Couldn't install: " + e.Message;
            return;
        }

        // Sign-in task and right-click entries should start the installed copy from now on.
        try { if (_autoStart.IsEnabled && Elevation.IsElevated) _autoStart.Enable(installed); } catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException) { }
        try { if (_menu.IsInstalled) _menu.Install(installed); } catch (UnauthorizedAccessException) { }
        Refresh();

        var ask = new Wpf.Ui.Controls.MessageBox
        {
            Title = "Installed",
            Content = $"PcWorkbench is in your Start menu{(DesktopShortcut ? " and on your desktop" : "")}.\n\n" +
                      "Switch to the installed copy now? This window closes and the installed one opens. " +
                      $"You can then delete the copy in {Path.GetDirectoryName(source)}.",
            PrimaryButtonText = "Switch now",
            CloseButtonText = "Later",
        };
        if (await ask.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        Process.Start(new ProcessStartInfo(installed, App.RestartedArg) { UseShellExecute = true });
        ((App)Application.Current).ExitApp();
    }

    [RelayCommand]
    private static void OpenDataFolder()
    {
        string dir = SelfInstaller.DataFolders[1];
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
    }

    /// <summary>Runs when Settings → Apps → Uninstall starts "PcWorkbench.exe --uninstall".</summary>
    public async Task UninstallAsync(bool quiet)
    {
        bool removeData = false;
        if (!quiet)
        {
            var ask = new Wpf.Ui.Controls.MessageBox
            {
                Title = "Uninstall PcWorkbench?",
                Content = "Removes PcWorkbench, its Start menu and desktop shortcuts, its sign-in task and its right-click entries.\n\n" +
                          "Your settings, timeline history and registry/tweak backups can stay (in case you reinstall) or go too.\n\n" +
                          "Tweaks and other changes you made stay as they are: undo them first if you want Windows' defaults back.",
                PrimaryButtonText = "Uninstall, keep my data",
                SecondaryButtonText = "Uninstall and delete everything",
                CloseButtonText = "Cancel",
            };
            var result = await ask.ShowDialogAsync();
            if (result == Wpf.Ui.Controls.MessageBoxResult.None) return;
            removeData = result == Wpf.Ui.Controls.MessageBoxResult.Secondary;
        }

        try { if (_autoStart.IsEnabled) _autoStart.Disable(); } catch (Exception e) when (e is UnauthorizedAccessException or InvalidOperationException) { }
        try { if (_menu.IsInstalled) _menu.Remove(); } catch (UnauthorizedAccessException) { }
        _installer.Uninstall(removeData, SelfInstaller.DataFolders,
            deleteProgramFolderAfterExit: _installer.IsRunningFromInstallFolder(Environment.ProcessPath) || _installer.IsInstalled);
        ((App)Application.Current).ExitApp();
    }
}
