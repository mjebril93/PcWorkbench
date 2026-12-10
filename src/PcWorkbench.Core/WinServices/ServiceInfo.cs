namespace PcWorkbench.Core.WinServices;

public enum StartMode { Automatic, AutomaticDelayed, Manual, Disabled, Other }

public sealed record ServiceInfo(
    string Name,
    string DisplayName,
    string? Description,
    string State,
    StartMode StartMode,
    string? ImagePath,
    string? Publisher,
    int ProcessId,
    string? Account,
    bool IsMicrosoft,
    bool IsProtected,
    bool IsPerUserInstance,
    IReadOnlyList<string> Dependents)
{
    public bool IsRunning => State == "Running";
    public bool IsStopped => State == "Stopped";
    /// <summary>Start type can be changed (per-user copies inherit theirs from a template and reset at sign-in).</summary>
    public bool CanChangeStartMode => !IsProtected && !IsPerUserInstance && StartMode != StartMode.Other;
}

public sealed record ServiceChange(string Name, string DisplayName, StartMode From, StartMode To, DateTime When);

public static class StartModes
{
    public static readonly StartMode[] Choosable = [StartMode.Automatic, StartMode.AutomaticDelayed, StartMode.Manual, StartMode.Disabled];

    public static string Label(StartMode m) => m switch
    {
        StartMode.Automatic => "Automatic",
        StartMode.AutomaticDelayed => "Automatic (delayed)",
        StartMode.Manual => "Manual",
        StartMode.Disabled => "Disabled",
        _ => "Boot / system",
    };
}
