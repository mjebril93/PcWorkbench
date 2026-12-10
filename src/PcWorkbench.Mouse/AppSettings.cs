namespace PcWorkbench.Mouse;

/// <summary>Preferences for the app itself (not the mouse).</summary>
public sealed record AppSettings
{
    /// <summary>Closing the window keeps MouseMaster running in the tray, so remapping keeps working.</summary>
    public bool CloseToTray { get; init; } = true;

    /// <summary>The profile applied most recently, shown in the tray menu.</summary>
    public string? ActiveProfile { get; init; }

    /// <summary>Switch profiles automatically by the app in front. See <see cref="Profiles.AutoSwitch"/>.</summary>
    public bool AutoSwitch { get; init; }

    /// <summary>Which profile to use for which app.</summary>
    public List<AppRule> AppRules { get; init; } = [];

    /// <summary>Profile for apps with no rule. Empty means stay on the current profile.</summary>
    public string? DefaultProfile { get; init; }

    /// <summary>Global key combo that cycles through profiles, e.g. "Ctrl+Alt+P". Empty means off.</summary>
    public string CycleHotkey { get; init; } = "";
}

/// <param name="App">Program name as Windows reports it, e.g. "chrome" or "chrome.exe".</param>
/// <param name="Profile">Profile to apply while that app is in front.</param>
public sealed record AppRule(string App, string Profile);

public sealed class AppSettingsStore
{
    private readonly string _path;

    public AppSettingsStore(string path)
    {
        _path = path;
    }

    /// <summary>%AppData%\MouseMaster\settings.json</summary>
    public static AppSettingsStore CreateDefault() => new(Path.Combine(AppInfo.DataDirectory, "settings.json"));

    public AppSettings Load() => JsonFile.Read<AppSettings>(_path) ?? new AppSettings();

    public void Save(AppSettings settings) => JsonFile.Write(_path, settings);
}
