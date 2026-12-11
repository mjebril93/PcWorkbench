using System.Diagnostics;
using Microsoft.Win32;

namespace PcWorkbench.Core.Privacy;

/// <summary>A device or permission whose use Windows records per app.</summary>
public sealed record Capability(string Id, string Name, string SettingsUri);

/// <summary>One app's most recent use of a capability, from Windows' own record.</summary>
public sealed record CapabilityUse(
    Capability Capability,
    string Key,            // stable id: "<capability>|<registry key name>"
    string AppName,        // friendly name ("Discord", "Camera")
    string? Path,          // exe path for desktop apps, null for Store apps
    bool IsStoreApp,
    DateTime? LastStart,
    DateTime? LastStop,
    bool InUse);

/// <summary>
/// Reads which apps used the microphone, camera and location, and when. Windows keeps this under
/// HKCU\...\CapabilityAccessManager\ConsentStore\&lt;capability&gt;: one subkey per Store app, and per desktop app
/// under "NonPackaged" (the exe path with '\' written as '#'), each with LastUsedTimeStart/Stop as FILETIMEs.
/// A Stop of 0 means the app is using it right now. Read-only: nothing here changes a permission.
/// </summary>
public static class PrivacyRadar
{
    public static readonly Capability Microphone = new("microphone", "microphone", "ms-settings:privacy-microphone");
    public static readonly Capability Camera = new("webcam", "camera", "ms-settings:privacy-webcam");
    public static readonly Capability Location = new("location", "location", "ms-settings:privacy-location");
    public static IReadOnlyList<Capability> All { get; } = [Microphone, Camera, Location];

    public const string ConsentStore = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";

    /// <summary>Every recorded use, newest first. <paramref name="root"/> is for tests (defaults to HKCU).</summary>
    public static IReadOnlyList<CapabilityUse> Read(RegistryKey? root = null, string storePath = ConsentStore)
    {
        root ??= Registry.CurrentUser;
        var list = new List<CapabilityUse>();
        foreach (var cap in All)
        {
            using var capKey = root.OpenSubKey($@"{storePath}\{cap.Id}");
            if (capKey is null) continue;
            foreach (var sub in capKey.GetSubKeyNames())
            {
                using var appKey = capKey.OpenSubKey(sub);
                if (appKey is null) continue;
                if (sub.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var exeKeyName in appKey.GetSubKeyNames())
                    {
                        using var exeKey = appKey.OpenSubKey(exeKeyName);
                        if (exeKey is not null && Make(cap, $"NonPackaged#{exeKeyName}", exeKey, isStore: false, exeKeyName) is { } use)
                            list.Add(use);
                    }
                }
                else if (Make(cap, sub, appKey, isStore: true, sub) is { } use)
                {
                    list.Add(use);
                }
            }
        }
        return list.OrderByDescending(u => u.InUse).ThenByDescending(u => u.LastStart ?? DateTime.MinValue).ToList();
    }

    private static CapabilityUse? Make(Capability cap, string keyId, RegistryKey key, bool isStore, string rawName)
    {
        var start = FileTime(key.GetValue("LastUsedTimeStart"));
        var stopRaw = key.GetValue("LastUsedTimeStop");
        if (start is null) return null; // allowed but never used
        var stop = FileTime(stopRaw);
        bool inUse = stopRaw is long s && s == 0;
        string? path = isStore ? null : rawName.Replace('#', '\\');
        string name = isStore ? StoreAppName(rawName) : DesktopAppName(path!);
        return new CapabilityUse(cap, $"{cap.Id}|{keyId}", name, path, isStore, start, stop, inUse);
    }

    private static DateTime? FileTime(object? value) =>
        value is long ft && ft > 0 ? DateTime.FromFileTime(ft) : null;

    /// <summary>"Microsoft.WindowsCamera_8wekyb3d8bbwe" → "Windows Camera".</summary>
    public static string StoreAppName(string packageFamily)
    {
        string name = packageFamily.Split('_')[0];
        int dot = name.LastIndexOf('.');
        if (dot >= 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return Known.TryGetValue(name, out var known) ? known : SplitWords(name);
    }

    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["WindowsCamera"] = "Camera",
        ["ScreenSketch"] = "Snipping Tool",
        ["XboxGamingOverlay"] = "Xbox Game Bar",
        ["WebExperience"] = "Windows widgets",
        ["immersivecontrolpanel"] = "Windows Settings",
        ["WindowsSoundRecorder"] = "Sound Recorder",
        ["WindowsMaps"] = "Maps",
        ["BingWeather"] = "Weather",
        ["Teams"] = "Microsoft Teams",
        ["MSTeams"] = "Microsoft Teams",
    };

    /// <summary>The program's own description (e.g. "Discord"), else its file name without ".exe".</summary>
    public static string DesktopAppName(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(info.FileDescription)) return info.FileDescription.Trim();
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return TidyExeName(System.IO.Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>Game builds are often named like "DriveBeyondHorizons-Win64-Shipping": keep "Drive Beyond Horizons".</summary>
    public static string TidyExeName(string name)
    {
        string tidy = System.Text.RegularExpressions.Regex.Replace(name, @"[-_](Win(64|32|GDK)|WinGDK)([-_](Shipping|Test|Development|Release))?$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return tidy.Length == 0 ? name : SplitWords(tidy);
    }

    private static string SplitWords(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            if (i > 0 && char.IsUpper(s[i]) && char.IsLower(s[i - 1])) sb.Append(' ');
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    /// <summary>"in use now", "2 min ago", "yesterday 21:14", "3 Mar 2026".</summary>
    public static string When(CapabilityUse u, DateTime now)
    {
        if (u.InUse) return "in use now";
        if (u.LastStart is not { } t) return "never";
        var ago = now - t;
        if (ago < TimeSpan.FromMinutes(1)) return "just now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} min ago";
        if (t.Date == now.Date) return $"today {t:HH:mm}";
        if (t.Date == now.Date.AddDays(-1)) return $"yesterday {t:HH:mm}";
        if (ago < TimeSpan.FromDays(7)) return $"{t:dddd HH:mm}";
        return t.Year == now.Year ? $"{t:d MMM}" : $"{t:d MMM yyyy}";
    }
}
