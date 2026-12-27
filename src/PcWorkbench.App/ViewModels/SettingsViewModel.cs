using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Alerts;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly ISettingsStore _store;
    private readonly IAutoStart _autoStart;
    private readonly AlertService _alerts;
    private readonly ExplorerMenu _menu;
    private bool _loading;

    public SettingsViewModel(ISettingsStore store, IAutoStart autoStart, AlertService alerts, ExplorerMenu menu, InstallViewModel install, UpdatesViewModel updates, BackupViewModel backup)
    {
        Backup = backup;
        Install = install;
        Updates = updates;
        _menu = menu;
        _store = store;
        _autoStart = autoStart;
        _alerts = alerts;
        Load();
    }

    public InstallViewModel Install { get; }
    public UpdatesViewModel Updates { get; }
    public BackupViewModel Backup { get; }
    public ObservableCollection<TempAlert> History => _alerts.History;
    public bool IsElevated { get; } = Elevation.IsElevated;

    [ObservableProperty] private bool _alertsEnabled;
    [ObservableProperty] private bool _lowSpaceAlert;
    [ObservableProperty] private string _commandBarHotkey = "Alt+Shift+Space";
    [ObservableProperty] private string? _commandBarNote;
    public string[] HotkeyChoices { get; } = Services.HotkeyService.Choices;
    [ObservableProperty] private double _cpuLimit;
    [ObservableProperty] private double _gpuLimit;
    [ObservableProperty] private double _driveLimit;
    [ObservableProperty] private double _sustainSeconds;
    [ObservableProperty] private double _repeatMinutes;
    [ObservableProperty] private bool _minimizeToTray;
    [ObservableProperty] private bool _showTempInTray;

    [ObservableProperty] private bool _explorerMenuEnabled;
    [ObservableProperty] private string? _explorerMenuNote;

    [ObservableProperty] private bool _startAtSignIn;
    [ObservableProperty] private string? _autoStartNote;
    [ObservableProperty] private string? _autoStartError;

    private void Load()
    {
        _loading = true;
        var s = _store.Current;
        AlertsEnabled = s.AlertsEnabled;
        LowSpaceAlert = s.LowSpaceAlert;
        CpuLimit = s.CpuLimitC;
        GpuLimit = s.GpuLimitC;
        DriveLimit = s.DriveLimitC;
        SustainSeconds = s.SustainSeconds;
        RepeatMinutes = s.RepeatMinutes;
        MinimizeToTray = s.MinimizeToTrayOnClose;
        ShowTempInTray = s.ShowTempInTrayIcon;
        CommandBarHotkey = HotkeyChoices.Contains(s.CommandBarHotkey) ? s.CommandBarHotkey : HotkeyChoices[0];
        RefreshCommandBarNote();
        RefreshAutoStart();
        _loading = false;
    }

    public void RefreshAutoStart()
    {
        bool was = _loading;
        _loading = true;
        StartAtSignIn = _autoStart.IsEnabled;
        ExplorerMenuEnabled = _menu.IsInstalled;
        _loading = was;

        string? menuExe = _menu.InstalledExe;
        ExplorerMenuNote = menuExe is not null && Environment.ProcessPath is { } exe && !string.Equals(menuExe, exe, StringComparison.OrdinalIgnoreCase)
            ? $"The menu opens a different copy: {menuExe}. Switch this off and on to use this one."
            : "Adds \"Unlock with PcWorkbench\" to files and folders, and \"Analyze disk usage\" to folders and drives. On Windows 11 they're under \"Show more options\".";

        string? registered = _autoStart.RegisteredPath;
        string? current = Environment.ProcessPath;
        AutoStartNote =
            registered is not null && current is not null && !string.Equals(Path.GetFullPath(registered), current, StringComparison.OrdinalIgnoreCase)
                ? $"Sign-in starts a different copy: {registered}. Switch this off and on to use this one."
            : !IsElevated ? "Changing this needs administrator rights (it creates a scheduled task, because Windows won't auto-start admin apps any other way)."
            : current is not null && current.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase)
                ? "This is a development build. For daily use, switch this on from the published PcWorkbench.exe instead."
            : null;
    }

    private static int Clamp(double v, int min, int max) => (int)Math.Clamp(Math.Round(double.IsNaN(v) ? min : v), min, max);

    partial void OnAlertsEnabledChanged(bool value) => Save(s => s.AlertsEnabled = value);
    partial void OnLowSpaceAlertChanged(bool value) => Save(s => s.LowSpaceAlert = value);
    partial void OnCommandBarHotkeyChanged(string value) => Save(s => s.CommandBarHotkey = value);

    public void RefreshCommandBarNote()
    {
        if (System.Windows.Application.Current is not App app) return;
        CommandBarNote = app.CommandBarHotkeyProblem
            ?? (app.CommandBarHotkeyActive is { } k
                ? $"Press {k} anywhere to open it. Works while PcWorkbench runs (also from the notification area)."
                  + (k == "Alt+Space" ? " Note: this replaces Windows' Alt+Space window menu (Move, Size, Minimize) in every app." : "")
                : "Off. You can still open it from the tray icon's menu.");
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private static void OpenCommandBar() => (System.Windows.Application.Current as App)?.ShowCommandBar(null);
    partial void OnCpuLimitChanged(double value) => Save(s => s.CpuLimitC = Clamp(value, 40, 110));
    partial void OnGpuLimitChanged(double value) => Save(s => s.GpuLimitC = Clamp(value, 40, 110));
    partial void OnDriveLimitChanged(double value) => Save(s => s.DriveLimitC = Clamp(value, 30, 90));
    partial void OnSustainSecondsChanged(double value) => Save(s => s.SustainSeconds = Clamp(value, 0, 300));
    partial void OnRepeatMinutesChanged(double value) => Save(s => s.RepeatMinutes = Clamp(value, 1, 240));
    partial void OnMinimizeToTrayChanged(bool value) => Save(s => s.MinimizeToTrayOnClose = value);
    partial void OnShowTempInTrayChanged(bool value) => Save(s => s.ShowTempInTrayIcon = value);

    private void Save(Action<AppSettings> change)
    {
        if (!_loading) _store.Update(change);
    }

    partial void OnExplorerMenuEnabledChanged(bool value)
    {
        if (_loading) return;
        if (value) _menu.Install(Environment.ProcessPath!);
        else _menu.Remove();
        RefreshAutoStart();
    }

    partial void OnStartAtSignInChanged(bool value)
    {
        if (_loading) return;
        AutoStartError = null;
        try
        {
            if (value) _autoStart.Enable(Environment.ProcessPath!);
            else _autoStart.Disable();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            AutoStartError = IsElevated ? $"Couldn't change it: {e.Message}" : "Restart as administrator to change this.";
        }
        RefreshAutoStart();
    }

    [RelayCommand]
    private void SendTestAlert() => _alerts.SendTestAlert();

    [RelayCommand]
    private void RestoreDefaults()
    {
        var d = new AppSettings();
        CpuLimit = d.CpuLimitC;
        GpuLimit = d.GpuLimitC;
        DriveLimit = d.DriveLimitC;
        SustainSeconds = d.SustainSeconds;
        RepeatMinutes = d.RepeatMinutes;
    }

    [RelayCommand]
    private void ClearHistory() => History.Clear();
}
