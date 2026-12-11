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

    /// <summary>Global shortcut for the command bar, e.g. "Alt+Shift+Space"; "Off" disables it. (Ctrl+Alt+Space clashes with Claude's quick entry.)</summary>
    public string CommandBarHotkey { get; set; } = "Alt+Shift+Space";

    /// <summary>winget package ids the user chose to ignore on the App updates page.</summary>
    public string[] IgnoredAppUpdates { get; set; } = [];

    /// <summary>Sentinel: check startup, services, tasks, right-click entries, apps, hosts and Defender every 15 minutes.</summary>
    public bool SentinelEnabled { get; set; } = true;

    /// <summary>Sentinel: show a notification when something new can run automatically.</summary>
    public bool SentinelNotify { get; set; } = true;

    /// <summary>PC timeline: record temps, load and the busiest programs once a minute (kept 7 days).</summary>
    public bool TimelineEnabled { get; set; } = true;

    /// <summary>When the "cooling getting worse" notification was last shown (at most weekly).</summary>
    public DateTime? CoolingAlertShown { get; set; }

    /// <summary>Time of the newest blue screen already notified about, so each one is reported once.</summary>
    public DateTime? BlueScreenSeen { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
