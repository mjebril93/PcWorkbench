using System.Diagnostics;
using Microsoft.Win32;

namespace PcWorkbench.Core.Install;

/// <summary>Where an installation lives. The defaults are the normal per-user locations; tests point them at temp folders.</summary>
public sealed record InstallLocations(string ProgramDir, string StartMenuDir, string DesktopDir, string UninstallKey)
{
    public const string AppName = "PcWorkbench";

    public static InstallLocations Default => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + AppName);

    public string ExePath => Path.Combine(ProgramDir, AppName + ".exe");
    public string StartMenuShortcut => Path.Combine(StartMenuDir, AppName + ".lnk");
    public string DesktopShortcut => Path.Combine(DesktopDir, AppName + ".lnk");
}

/// <summary>
/// PcWorkbench is a single exe that installs itself: it copies itself to %LOCALAPPDATA%\Programs\PcWorkbench,
/// adds Start menu (and optionally desktop) shortcuts and registers in Settings → Apps with an uninstaller.
/// No setup program, no machine-wide changes.
/// </summary>
public sealed class SelfInstaller(InstallLocations? locations = null)
{
    public InstallLocations Locations { get; } = locations ?? InstallLocations.Default;

    public bool IsInstalled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Locations.UninstallKey);
            return key is not null && File.Exists(Locations.ExePath);
        }
    }

    public bool IsRunningFromInstallFolder(string? exePath) =>
        exePath is not null && string.Equals(Path.GetFullPath(exePath), Path.GetFullPath(Locations.ExePath), StringComparison.OrdinalIgnoreCase);

    public string? InstalledVersion
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Locations.UninstallKey);
            return key?.GetValue("DisplayVersion") as string;
        }
    }

    /// <summary>Copies <paramref name="sourceExe"/> into place (replacing an older copy) and registers it. Returns the installed exe path.</summary>
    public string Install(string sourceExe, string version, bool desktopShortcut)
    {
        Directory.CreateDirectory(Locations.ProgramDir);
        if (!IsRunningFromInstallFolder(sourceExe))
        {
            // Copy to a temp name first so a failed copy never leaves a broken exe in place.
            string tmp = Locations.ExePath + ".new";
            File.Copy(sourceExe, tmp, overwrite: true);
            File.Move(tmp, Locations.ExePath, overwrite: true);
        }

        Directory.CreateDirectory(Locations.StartMenuDir);
        Shortcuts.Create(Locations.StartMenuShortcut, Locations.ExePath, "Clean, monitor and control your PC");
        if (desktopShortcut) Shortcuts.Create(Locations.DesktopShortcut, Locations.ExePath, "Clean, monitor and control your PC");
        else if (File.Exists(Locations.DesktopShortcut)) File.Delete(Locations.DesktopShortcut);

        long sizeKb = new FileInfo(Locations.ExePath).Length / 1024;
        using var key = Registry.CurrentUser.CreateSubKey(Locations.UninstallKey, writable: true);
        key.SetValue("DisplayName", InstallLocations.AppName);
        key.SetValue("DisplayVersion", version);
        key.SetValue("Publisher", InstallLocations.AppName);
        key.SetValue("DisplayIcon", Locations.ExePath + ",0");
        key.SetValue("InstallLocation", Locations.ProgramDir);
        key.SetValue("UninstallString", $"\"{Locations.ExePath}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{Locations.ExePath}\" --uninstall --quiet");
        key.SetValue("InstallDate", DateTime.Today.ToString("yyyyMMdd"));
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, sizeKb), RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        return Locations.ExePath;
    }

    /// <summary>After an update replaced the installed exe: shows the new version and size in Settings → Apps.</summary>
    public void RecordVersion(string version)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Locations.UninstallKey, writable: true);
        if (key is null || !File.Exists(Locations.ExePath)) return;
        key.SetValue("DisplayVersion", version);
        key.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, new FileInfo(Locations.ExePath).Length / 1024), RegistryValueKind.DWord);
    }

    /// <summary>
    /// Removes shortcuts and the Apps entry, optionally the settings and history, then deletes the program folder
    /// a few seconds after this process exits (a running exe can't delete itself).
    /// </summary>
    public void Uninstall(bool removeData, IEnumerable<string> dataFolders, bool deleteProgramFolderAfterExit = true)
    {
        foreach (var lnk in new[] { Locations.StartMenuShortcut, Locations.DesktopShortcut })
            if (File.Exists(lnk)) File.Delete(lnk);
        Registry.CurrentUser.DeleteSubKeyTree(Locations.UninstallKey, throwOnMissingSubKey: false);

        if (removeData)
            foreach (var dir in dataFolders)
                try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        if (deleteProgramFolderAfterExit && Directory.Exists(Locations.ProgramDir))
        {
            // Waits ~3 s for this process to exit, then removes the folder. Quoted path, fixed command: nothing user-controlled.
            Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"{Locations.ProgramDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath(),
            });
        }
    }

    /// <summary>The folders PcWorkbench keeps settings, history and backups in.</summary>
    public static IReadOnlyList<string> DataFolders =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), InstallLocations.AppName),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), InstallLocations.AppName),
    ];
}

public static class Shortcuts
{
    /// <summary>Creates a .lnk with the Windows Script Host shell object (present on every Windows).</summary>
    public static void Create(string lnkPath, string target, string description)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("Windows Script Host isn't available.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic link = shell.CreateShortcut(lnkPath);
            link.TargetPath = target;
            link.WorkingDirectory = Path.GetDirectoryName(target);
            link.Description = description;
            link.IconLocation = target + ",0";
            link.Save();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(link);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
