namespace PcWorkbench.Core.SystemInfo;

public interface ISystemInfoService
{
    /// <summary>Static hardware/OS facts plus current memory, uptime and drive usage. Slow-ish (WMI): call off the UI thread.</summary>
    SystemSnapshot GetSnapshot();

    /// <summary>Cheap refresh of the values that change: memory, uptime, drives.</summary>
    SystemSnapshot Refresh(SystemSnapshot previous);
}
