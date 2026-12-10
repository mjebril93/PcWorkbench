namespace PcWorkbench.Core.Settings;

public sealed class AppSettings
{
    // Temperature alerts
    public bool AlertsEnabled { get; set; } = true;
    public int CpuLimitC { get; set; } = 85;
    public int GpuLimitC { get; set; } = 85;
    public int DriveLimitC { get; set; } = 60;
    /// <summary>A temperature must stay over its limit this long before an alert (ignores short spikes).</summary>
    public int SustainSeconds { get; set; } = 10;
    /// <summary>While something stays hot, remind again after this many minutes.</summary>
    public int RepeatMinutes { get; set; } = 15;

    // Tray
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowTempInTrayIcon { get; set; } = true;
    public bool TrayHintShown { get; set; }

    // Cleaning
    public bool RestorePointBeforeCleaning { get; set; } = true;

    /// <summary>Global shortcut for the command bar, e.g. "Ctrl+Alt+Space"; "Off" disables it.</summary>
    public string CommandBarHotkey { get; set; } = "Ctrl+Alt+Space";

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
