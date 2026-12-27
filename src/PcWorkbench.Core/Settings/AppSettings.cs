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

    /// <summary>A notification when a drive gets nearly full, and the level already told about per drive.</summary>
    public bool LowSpaceAlert { get; set; } = true;
    public Dictionary<string, string> LowSpaceTold { get; set; } = [];

    // Tray
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowTempInTrayIcon { get; set; } = true;
    public bool TrayHintShown { get; set; }

    // Cleaning
    public bool RestorePointBeforeCleaning { get; set; } = true;

    /// <summary>Junk cleaner: only remove temporary and crash files at least this many days old (1, 7, 30 or 90).</summary>
    public int JunkMinAgeDays { get; set; } = 1;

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

    /// <summary>The latest Windows start already checked for "slower than usual".</summary>
    public DateTime? BootSeen { get; set; }

    /// <summary>When the last "slow to start" notification was shown (at most one a week).</summary>
    public DateTime? BootAlertShown { get; set; }

    /// <summary>Weekly summary: a notification on Sunday evening with the week in a few lines.</summary>
    public bool WeeklySummaryEnabled { get; set; } = true;

    /// <summary>The Monday of the last week whose summary was shown, so each week is shown once.</summary>
    public DateTime? WeeklySummaryShown { get; set; }

    /// <summary>Electricity price per kWh in the user's currency; null until they enter it (Power page).</summary>
    public double? ElectricityPrice { get; set; }

    /// <summary>Currency symbol shown with costs; null = the PC's region.</summary>
    public string? Currency { get; set; }

    /// <summary>Watts of a monitor (or monitors) to add to the PC's own use; 0 = not counted.</summary>
    public double MonitorWatts { get; set; }

    /// <summary>Estimated watts for everything sensors don't measure (motherboard, memory, drives, fans); null = automatic.</summary>
    public double? RestOfPcWatts { get; set; }

    /// <summary>Record a report for each game session.</summary>
    public bool GameReportsEnabled { get; set; } = true;

    /// <summary>Show a notification with the report when a game closes (sessions over 5 minutes).</summary>
    public bool GameReportNotify { get; set; } = true;

    /// <summary>The "Ask your PC" model the user chose (an id from AiCatalog); null until they set it up.</summary>
    public string? AiModel { get; set; }

    /// <summary>When Ask your PC is set up, also write a short answer above command bar web results (on this PC).</summary>
    public bool AiWebAnswers { get; set; } = true;

    /// <summary>The phone remote is on (started with PcWorkbench when running as administrator).</summary>
    public bool RemoteEnabled { get; set; }

    /// <summary>The phone remote's port on the home network.</summary>
    public int RemotePort { get; set; } = 8765;

    /// <summary>Programs the user marked as games ("Add a game") and as not games.</summary>
    public string[] GamesIncluded { get; set; } = [];
    public string[] GamesExcluded { get; set; } = [];

    /// <summary>Extra folders to look for games in.</summary>
    public string[] GameFolders { get; set; } = [];

    /// <summary>The user's own names and pictures for games, by the game's folder or program. Replace, never change in place.</summary>
    public Dictionary<string, string> GameNames { get; set; } = [];
    public Dictionary<string, string> GamePictures { get; set; } = [];

    /// <summary>Ask GitHub once a day whether a newer PcWorkbench is out.</summary>
    public bool UpdateCheckEnabled { get; set; } = true;

    /// <summary>When the last update check got an answer.</summary>
    public DateTime? UpdateLastCheck { get; set; }

    /// <summary>The release (tag) the user chose to skip: no notification or badge for it.</summary>
    public string? UpdateSkipped { get; set; }

    /// <summary>The release (tag) the user was already told about, so each version is announced once.</summary>
    public string? UpdateNotified { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
