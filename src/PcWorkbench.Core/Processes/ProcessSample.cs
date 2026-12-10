namespace PcWorkbench.Core.Processes;

/// <summary>One process at one moment. <see cref="CreateTime"/> + <see cref="Pid"/> identify it (PIDs get reused).</summary>
public sealed record ProcessSample(
    int Pid,
    int ParentPid,
    string Name,
    long CreateTime,
    long CpuTime100ns,
    long PrivateWorkingSet,
    long WorkingSet,
    int Threads,
    int Handles,
    int SessionId)
{
    public (int, long) Key => (Pid, CreateTime);
}

public enum EndResult { Ended, NotRunning, AccessDenied, Protected, IsSelf, Failed }

public sealed record EndOutcome(EndResult Result, string Message);
