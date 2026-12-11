namespace PcWorkbench.Core.Crashes;

public enum CrashKind
{
    /// <summary>Windows stopped with a blue screen (a "bugcheck").</summary>
    BlueScreen,
    /// <summary>The PC turned off or restarted without shutting down: power loss, held power button, or a hard freeze.</summary>
    SuddenRestart,
    /// <summary>The graphics driver stopped responding and Windows restarted it (the screen flickers or goes black briefly).</summary>
    GraphicsReset,
    /// <summary>A program crashed (closed unexpectedly).</summary>
    AppCrash,
    /// <summary>A program stopped responding and was closed.</summary>
    AppHang,
}

/// <summary>One crash, from the event log, a Windows Error Reporting report or a crash dump.</summary>
public sealed record CrashRecord
{
    public required CrashKind Kind { get; init; }
    /// <summary>Local time.</summary>
    public required DateTime Time { get; init; }
    /// <summary>Blue screens and graphics resets: the stop code, e.g. 0x116.</summary>
    public uint? StopCode { get; init; }
    public IReadOnlyList<ulong> Parameters { get; init; } = [];
    /// <summary>Apps: the program file, e.g. "steam.exe".</summary>
    public string? App { get; init; }
    /// <summary>Apps: the friendly name when known, e.g. "Steam".</summary>
    public string? AppName { get; init; }
    public string? AppPath { get; init; }
    /// <summary>The faulting module (apps) or the driver blamed for a blue screen, e.g. "nvlddmkm.sys".</summary>
    public string? Module { get; init; }
    /// <summary>Apps: the exception code, e.g. "c0000005".</summary>
    public string? ExceptionCode { get; init; }
    public string? DumpPath { get; init; }
    public string? ReportId { get; init; }
    /// <summary>Sudden restarts: the power button was held down to turn the PC off.</summary>
    public bool PowerButton { get; init; }
    /// <summary>Where it was read from: "event log", "error report" or "crash dump".</summary>
    public string Source { get; init; } = "event log";

    /// <summary>"Steam", else a tidied file name ("Drive Beyond Horizons" from "DriveBeyondHorizons-Win64-Shipping.exe").</summary>
    public string DisplayApp => AppName
        ?? (App is { Length: > 0 } a ? Privacy.PrivacyRadar.TidyExeName(Path.GetFileNameWithoutExtension(a)) : "A program");
}
