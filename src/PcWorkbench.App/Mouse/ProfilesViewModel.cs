using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse;
using PcWorkbench.Mouse.Profiles;

namespace PcWorkbench.App.Mouse;

/// <summary>Backs the Profiles tab and the tray's profile list. (Tray and sign-in options live in PcWorkbench's Settings.)</summary>
public sealed class ProfilesViewModel : INotifyPropertyChanged
{
    private readonly ProfileStore _profiles;
    private readonly ProfileSwitcher _switcher;
    private readonly AppSettingsStore _appSettingsStore;
    private AppSettings _appSettings;
    private string _name = "";
    private string _status = "";
    private bool _autoSwitch;
    private string _defaultProfile = "";
    private string _cycleHotkey = "";

    public ProfilesViewModel(ProfileStore profiles, ProfileSwitcher switcher, AppSettingsStore appSettingsStore)
    {
        _profiles = profiles;
        _switcher = switcher;
        _appSettingsStore = appSettingsStore;
        _appSettings = appSettingsStore.Load();
        LoadAutoSwitch();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after a profile is applied, so the other tabs can show the new values.</summary>
    public event Action? ProfileApplied;

    /// <summary>Raised after the automatic-switching settings are saved, so the hotkey can be re-registered.</summary>
    public event Action? AutoSwitchSaved;

    public ObservableCollection<string> Names { get; } = [];

    /// <summary>Apps recently in front, newest first, to pick from when adding a rule.</summary>
    public ObservableCollection<string> RecentApps { get; } = [];

    public ObservableCollection<AppRuleRow> Rules { get; } = [];

    /// <summary>The saved settings, which is what automatic switching uses (not unsaved edits).</summary>
    public AppSettings AppSettings => _appSettings;

    public bool AutoSwitch { get => _autoSwitch; set => Set(ref _autoSwitch, value); }
    public string DefaultProfile { get => _defaultProfile; set => Set(ref _defaultProfile, value); }
    public string CycleHotkey { get => _cycleHotkey; set => Set(ref _cycleHotkey, value); }

    public string Name { get => _name; set => Set(ref _name, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string? ActiveProfile => _appSettings.ActiveProfile;
    public string ActiveText => ActiveProfile is { } p ? $"Active profile: {p}" : "No profile applied yet.";

    public void Refresh()
    {
        Names.Clear();
        foreach (var name in _profiles.List())
            Names.Add(name);
    }

    public void SaveCurrent()
    {
        _switcher.SaveCurrent(Name);
        Refresh();
        Status = $"Saved the current settings and button mappings as '{Name}'.";
    }

    public void Apply() => Apply(Name);

    public void Apply(string name)
    {
        _switcher.Apply(name);
        SaveAppSettings(_appSettings with { ActiveProfile = name });
        Status = $"Applied profile '{name}'.";
        ProfileApplied?.Invoke();
    }

    public void AddRule() => Rules.Add(new AppRuleRow(RecentApps.FirstOrDefault() ?? "", Names.FirstOrDefault() ?? ""));

    public void RemoveRule(AppRuleRow row) => Rules.Remove(row);

    /// <summary>Validates and saves the automatic-switching settings.</summary>
    public void SaveAutoSwitch()
    {
        var updated = _appSettings with
        {
            AutoSwitch = AutoSwitch,
            AppRules = Rules.Select(r => r.ToRule()).ToList(),
            DefaultProfile = string.IsNullOrWhiteSpace(DefaultProfile) ? null : DefaultProfile.Trim(),
            CycleHotkey = CycleHotkey.Trim(),
        };
        var errors = PcWorkbench.Mouse.Profiles.AutoSwitch.Validate(updated, Names);
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(" ", errors));
        SaveAppSettings(updated);
        Status = AutoSwitch ? "Saved. Automatic switching is on." : "Saved. Automatic switching is off.";
        AutoSwitchSaved?.Invoke();
    }

    public void LoadAutoSwitch()
    {
        AutoSwitch = _appSettings.AutoSwitch;
        DefaultProfile = _appSettings.DefaultProfile ?? "";
        CycleHotkey = _appSettings.CycleHotkey;
        Rules.Clear();
        foreach (var rule in _appSettings.AppRules)
            Rules.Add(new AppRuleRow(rule.App, rule.Profile));
    }

    public void NoteForegroundApp(string app)
    {
        RecentApps.Remove(app);
        RecentApps.Insert(0, app);
        while (RecentApps.Count > 10)
            RecentApps.RemoveAt(RecentApps.Count - 1);
    }

    public void Delete()
    {
        var name = Name;
        _profiles.Delete(name);
        if (string.Equals(ActiveProfile, name, StringComparison.OrdinalIgnoreCase))
            SaveAppSettings(_appSettings with { ActiveProfile = null });
        Refresh();
        Name = "";
        Status = $"Deleted profile '{name}'.";
    }

    private void SaveAppSettings(AppSettings settings)
    {
        _appSettingsStore.Save(settings);
        _appSettings = settings;
        Notify(nameof(ActiveProfile));
        Notify(nameof(ActiveText));
    }

    // Checkbox setters run inside data binding, which would swallow exceptions; show them instead.
    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Status = "Error: " + ex.Message;
        }
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        Notify(name);
    }
}
