using System.Text.Json;
using Microsoft.Win32;

namespace PcWorkbench.Core.Tweaks;

public enum RegHive { CurrentUser, LocalMachine }

/// <summary>One registry value a tweak sets. String values are written as REG_SZ, numbers as REG_DWORD.</summary>
public sealed record TweakValue(RegHive Hive, string Path, string Name, object On)
{
    /// <summary>When the value didn't exist before, turning the tweak off deletes this whole key (for keys that only exist for the tweak).</summary>
    public string? RemoveKeyWhenReverted { get; init; }
}

public enum TweakEffect { Immediate, RestartExplorer, SignOut }

public sealed record Tweak(string Id, string Category, string Title, string Description, IReadOnlyList<TweakValue> Values,
    TweakEffect Effect = TweakEffect.Immediate)
{
    public bool NeedsAdmin => Values.Any(v => v.Hive == RegHive.LocalMachine);
}

/// <summary>What a value looked like before PcWorkbench changed it.</summary>
public sealed record SavedValue(RegHive Hive, string Path, string Name, bool Existed, RegistryValueKind Kind, string? Text, int? Number);

public static class TweakCatalog
{
    private const string Adv = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string ClassicMenuKey = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    private static TweakValue U(string path, string name, object on) => new(RegHive.CurrentUser, path, name, on);
    private static TweakValue M(string path, string name, object on) => new(RegHive.LocalMachine, path, name, on);

    public static readonly IReadOnlyList<Tweak> All =
    [
        // ---- Privacy
        new("ads-id", "Privacy", "Turn off advertising ID",
            "Stops apps from using your advertising ID to show personalised ads.",
            [U(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0)]),
        new("tailored", "Privacy", "Turn off tailored experiences",
            "Microsoft won't use your diagnostic data for personalised tips, ads and recommendations.",
            [U(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0)]),
        new("lang-list", "Privacy", "Hide your language list from websites",
            "Websites can't read your installed languages to tailor content.",
            [U(@"Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1)]),
        new("track-launch", "Privacy", "Don't track app launches",
            "Windows stops recording which apps you open to sort Start and search results.",
            [U(Adv, "Start_TrackProgs", 0)]),
        new("inking", "Privacy", "Turn off inking and typing personalisation",
            "Stops collecting what you type and write by hand to build a personal dictionary.",
            [U(@"Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1),
             U(@"Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1),
             U(@"Software\Microsoft\InputPersonalization\TrainedDataStore", "HarvestContacts", 0)]),
        new("feedback", "Privacy", "Never ask for feedback",
            "No more \"How likely are you to recommend Windows?\" pop-ups.",
            [U(@"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0)]),
        new("telemetry", "Privacy", "Send only required diagnostic data",
            "Limits diagnostic data to the minimum Windows needs (the \"Required\" level). Machine-wide.",
            [M(@"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 1)]),
        new("activity", "Privacy", "Turn off activity history",
            "Windows stops keeping and uploading a history of the apps, files and sites you use. Machine-wide.",
            [M(@"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0),
             M(@"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0)]),

        // ---- Start, search & ads
        new("bing", "Start, search and ads", "Remove Bing web results from Start search",
            "Searching in Start only finds your apps, files and settings, not web pages.",
            [U(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1)], TweakEffect.RestartExplorer),
        new("start-recs", "Start, search and ads", "Hide Start menu recommendations and promotions",
            "Removes tips, promoted apps and account nags from the Start menu.",
            [U(Adv, "Start_IrisRecommendations", 0), U(Adv, "Start_AccountNotifications", 0)], TweakEffect.RestartExplorer),
        new("settings-ads", "Start, search and ads", "Hide suggested content in Settings",
            "No more promoted apps and offers inside the Settings app.",
            [U(Cdm, "SubscribedContent-338393Enabled", 0), U(Cdm, "SubscribedContent-353694Enabled", 0), U(Cdm, "SubscribedContent-353696Enabled", 0)]),
        new("tips", "Start, search and ads", "Turn off tips and suggestions notifications",
            "Windows stops sending \"Get tips and suggestions\" notifications.",
            [U(Cdm, "SubscribedContent-338389Enabled", 0)]),
        new("lockscreen", "Start, search and ads", "Remove fun facts and tips from the lock screen",
            "The lock screen shows just your picture, without overlays and promotions.",
            [U(Cdm, "RotatingLockScreenOverlayEnabled", 0), U(Cdm, "SubscribedContent-338387Enabled", 0)]),
        new("silent-apps", "Start, search and ads", "Stop automatic installs of suggested apps",
            "Windows stops quietly installing promoted apps and games.",
            [U(Cdm, "SilentInstalledAppsEnabled", 0), U(Cdm, "PreInstalledAppsEnabled", 0), U(Cdm, "OemPreInstalledAppsEnabled", 0)]),
        new("scoobe", "Start, search and ads", "Stop \"Finish setting up your device\" screens",
            "No more full-screen prompts after updates asking you to sign up for Microsoft services.",
            [U(@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0)]),

        // ---- Explorer & taskbar
        new("classic-menu", "Explorer and taskbar", "Full right-click menu (Windows 10 style)",
            "Right-click shows every option straight away, without \"Show more options\".",
            [U(ClassicMenuKey + @"\InprocServer32", "", "") with { RemoveKeyWhenReverted = ClassicMenuKey }], TweakEffect.RestartExplorer),
        new("extensions", "Explorer and taskbar", "Show file extensions",
            "See .exe, .pdf, .jpg and so on, so a file named \"photo.jpg.exe\" can't pass as a picture.",
            [U(Adv, "HideFileExt", 0)], TweakEffect.RestartExplorer),
        new("hidden", "Explorer and taskbar", "Show hidden files and folders",
            "Shows files Windows normally hides, like AppData.",
            [U(Adv, "Hidden", 1)], TweakEffect.RestartExplorer),
        new("this-pc", "Explorer and taskbar", "Open File Explorer to This PC",
            "File Explorer starts on your drives instead of Home.",
            [U(Adv, "LaunchTo", 1)]),
        new("end-task", "Explorer and taskbar", "Add \"End task\" to taskbar right-click",
            "Right-click an app on the taskbar to close it even when it's frozen.",
            [U(Adv + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1)]),

        // ---- Gaming & input
        new("game-dvr", "Gaming and input", "Turn off background game recording",
            "Stops Xbox Game Bar recording gameplay in the background, which costs performance.",
            [U(@"System\GameConfigStore", "GameDVR_Enabled", 0), U(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0)]),
        new("sticky-keys", "Gaming and input", "No Sticky Keys prompt when pressing Shift 5 times",
            "Stops the pop-up that interrupts games. Sticky Keys itself still works from Settings.",
            [U(@"Control Panel\Accessibility\StickyKeys", "Flags", "506")], TweakEffect.SignOut),
        new("mouse-accel", "Gaming and input", "Turn off mouse acceleration",
            "Turns off \"Enhance pointer precision\", so the pointer moves the same distance however fast you move the mouse.",
            [U(@"Control Panel\Mouse", "MouseSpeed", "0"), U(@"Control Panel\Mouse", "MouseThreshold1", "0"), U(@"Control Panel\Mouse", "MouseThreshold2", "0")],
            TweakEffect.SignOut),
    ];
}

public sealed record TweakState(Tweak Tweak, bool IsOn, bool IsPartial);

/// <summary>
/// Applies and reverts tweaks. Before the first change to a value, its original state is saved; reverting puts
/// exactly that back (or deletes the value if it didn't exist). Backups live in %LOCALAPPDATA%\PcWorkbench\tweaks-backup.json.
/// </summary>
public sealed class TweakEngine
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _backupPath;
    private readonly Func<RegHive, string, (RegistryKey Root, string Path)> _locate;
    private readonly Lock _lock = new();

    /// <param name="locate">Maps a tweak's hive and path to a real key; tests redirect everything under a scratch key.</param>
    public TweakEngine(string? backupPath = null, Func<RegHive, string, (RegistryKey, string)>? locate = null)
    {
        _backupPath = backupPath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "tweaks-backup.json");
        _locate = locate ?? ((hive, path) => (hive == RegHive.LocalMachine ? Registry.LocalMachine : Registry.CurrentUser, path));
    }

    public TweakState Read(Tweak t)
    {
        int matching = t.Values.Count(v => Matches(v));
        return new TweakState(t, matching == t.Values.Count, matching > 0 && matching < t.Values.Count);
    }

    private bool Matches(TweakValue v)
    {
        var (root, path) = _locate(v.Hive, v.Path);
        using var key = root.OpenSubKey(path);
        var cur = key?.GetValue(v.Name);
        return v.On switch
        {
            int n => cur is int i && i == n,
            string s => cur is string c && c == s,
            _ => false,
        };
    }

    public bool HasBackup(Tweak t)
    {
        lock (_lock) return LoadBackups().ContainsKey(t.Id);
    }

    /// <summary>Turns a tweak on (saving the originals first) or off (restoring them). Throws UnauthorizedAccessException without rights.</summary>
    public void Set(Tweak t, bool on)
    {
        lock (_lock)
        {
            var backups = LoadBackups();
            if (on)
            {
                if (!backups.ContainsKey(t.Id))
                {
                    backups[t.Id] = t.Values.Select(Capture).ToList();
                    SaveBackups(backups); // saved before anything changes
                }
                foreach (var v in t.Values) Write(v);
            }
            else
            {
                if (backups.TryGetValue(t.Id, out var saved))
                {
                    foreach (var (v, s) in t.Values.Zip(saved)) Restore(v, s);
                    backups.Remove(t.Id);
                    SaveBackups(backups);
                }
                else
                {
                    // Applied by something else (or before PcWorkbench): go back to Windows' default by removing the values.
                    foreach (var v in t.Values) Restore(v, new SavedValue(v.Hive, v.Path, v.Name, false, RegistryValueKind.Unknown, null, null));
                }
            }
        }
    }

    private SavedValue Capture(TweakValue v)
    {
        var (root, path) = _locate(v.Hive, v.Path);
        using var key = root.OpenSubKey(path);
        if (key?.GetValue(v.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } value)
            return new SavedValue(v.Hive, v.Path, v.Name, false, RegistryValueKind.Unknown, null, null);
        var kind = key.GetValueKind(v.Name);
        return value switch
        {
            int n => new SavedValue(v.Hive, v.Path, v.Name, true, kind, null, n),
            string s => new SavedValue(v.Hive, v.Path, v.Name, true, kind, s, null),
            _ => new SavedValue(v.Hive, v.Path, v.Name, true, kind, value.ToString(), null),
        };
    }

    private void Write(TweakValue v)
    {
        var (root, path) = _locate(v.Hive, v.Path);
        using var key = root.CreateSubKey(path, writable: true) ?? throw new UnauthorizedAccessException($"Can't open {path}.");
        if (v.On is int n) key.SetValue(v.Name, n, RegistryValueKind.DWord);
        else key.SetValue(v.Name, (string)v.On, RegistryValueKind.String);
    }

    private void Restore(TweakValue v, SavedValue s)
    {
        var (root, path) = _locate(v.Hive, v.Path);
        if (!s.Existed)
        {
            if (v.RemoveKeyWhenReverted is { } whole)
            {
                var (r2, p2) = _locate(v.Hive, whole);
                r2.DeleteSubKeyTree(p2, throwOnMissingSubKey: false);
                return;
            }
            using var key = root.OpenSubKey(path, writable: true);
            key?.DeleteValue(v.Name, throwOnMissingValue: false);
            return;
        }
        using var k = root.CreateSubKey(path, writable: true) ?? throw new UnauthorizedAccessException($"Can't open {path}.");
        if (s.Number is { } n) k.SetValue(v.Name, n, s.Kind is RegistryValueKind.DWord or RegistryValueKind.Unknown ? RegistryValueKind.DWord : s.Kind);
        else k.SetValue(v.Name, s.Text ?? "", s.Kind is RegistryValueKind.ExpandString ? RegistryValueKind.ExpandString : RegistryValueKind.String);
    }

    private Dictionary<string, List<SavedValue>> LoadBackups()
    {
        try
        {
            return File.Exists(_backupPath)
                ? JsonSerializer.Deserialize<Dictionary<string, List<SavedValue>>>(File.ReadAllText(_backupPath)) ?? []
                : [];
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return [];
        }
    }

    private void SaveBackups(Dictionary<string, List<SavedValue>> backups)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_backupPath)!);
        string tmp = _backupPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(backups, Json));
        File.Move(tmp, _backupPath, overwrite: true);
    }
}
