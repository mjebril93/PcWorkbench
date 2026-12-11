namespace PcWorkbench.Core.Sentinel;

/// <summary>The places programs use to run automatically or hook into Windows.</summary>
public static class WatchKind
{
    public const string Startup = "Startup";
    public const string Service = "Service";
    public const string Task = "Task";
    public const string ContextMenu = "ContextMenu";
    public const string App = "App";
    public const string Hosts = "Hosts";
    public const string DefenderExclusion = "DefenderExclusion";
    public const string Privacy = "Privacy";
    public const string Crash = "Crash";

    public static string Label(string kind) => kind switch
    {
        Startup => "startup entry",
        Service => "service",
        Task => "scheduled task",
        ContextMenu => "right-click entry",
        App => "app",
        Hosts => "hosts file entry",
        DefenderExclusion => "Defender exclusion",
        Privacy => "microphone, camera or location use",
        Crash => "blue screen",
        _ => kind,
    };
}

/// <summary>One watched thing. Detail is what's compared (command line, file path…); Enabled is tracked separately.</summary>
public sealed record WatchedItem(string Kind, string Key, string Name, string Detail, bool? Enabled = null);

public enum ChangeType { Added, Removed, Changed, TurnedOn }

public sealed record SentinelChange
{
    public required string Id { get; init; }
    public required DateTime Time { get; init; }
    public required string Kind { get; init; }
    public required string Key { get; init; }
    public required ChangeType Type { get; init; }
    public required string Name { get; init; }
    public string? Detail { get; init; }
    public string? OldDetail { get; init; }
    public bool Acknowledged { get; init; }

    public string Title => Kind == WatchKind.Privacy ? PrivacyTitle
        : Kind == WatchKind.Crash ? (Type == ChangeType.Removed ? "Old blue screen record cleared" : "Blue screen")
        : Type switch
    {
        ChangeType.Added => Kind == WatchKind.App ? "App installed" : $"New {WatchKind.Label(Kind)}",
        ChangeType.Removed => Kind == WatchKind.App ? "App removed" : $"{Capital(WatchKind.Label(Kind))} removed",
        ChangeType.TurnedOn => $"{Capital(WatchKind.Label(Kind))} switched back on",
        _ => $"{Capital(WatchKind.Label(Kind))} changed",
    };

    /// <summary>Changes worth a pop-up: new ways to auto-run, and anything touching security. Blue screens get their own
    /// notification from the crash watcher.</summary>
    public bool IsNotable => Kind != WatchKind.Crash && (Type != ChangeType.Removed && Kind != WatchKind.App
                             || Kind is WatchKind.DefenderExclusion or WatchKind.Hosts);

    /// <summary>Key is "&lt;capability&gt;|&lt;app key&gt;" (see PrivacyRadar).</summary>
    private string PrivacyTitle
    {
        get
        {
            string cap = Key.Split('|')[0] switch { "microphone" => "microphone", "webcam" => "camera", "location" => "location", var c => c };
            return Type == ChangeType.Removed ? $"{Capital(cap)} history cleared" : $"New app used your {cap}";
        }
    }

    private static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>A source's items, or null when the source couldn't be read this time (never treated as "all removed").</summary>
public sealed record SourceSnapshot(string Kind, IReadOnlyList<WatchedItem>? Items);

public sealed class Baseline
{
    public DateTime Taken { get; set; }
    public bool Elevated { get; set; }
    public Dictionary<string, List<WatchedItem>> Sources { get; set; } = [];
}
