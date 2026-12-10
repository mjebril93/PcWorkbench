using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PcWorkbench.Core.Processes;

public interface IProcessService
{
    IReadOnlyList<ProcessSample> Sample();
    string? GetImagePath(int pid);
    bool IsCritical(int pid, string name);
    EndOutcome End(ProcessSample process, bool tree);
    EndOutcome End(int pid, long createTime, string name, bool tree);
}

/// <summary>
/// Reads all processes in one NtQuerySystemInformation call (as Task Manager does): works without admin and
/// never throws per-process access errors. Ending a process re-checks its start time so a reused PID is never hit.
/// </summary>
public sealed class ProcessService : IProcessService
{
    // Ending these blue-screens or logs off Windows.
    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "System Idle Process", "Registry", "Secure System", "Memory Compression",
        "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "LsaIso.exe",
    };

    private readonly Dictionary<(int, long), string?> _paths = [];

    public IReadOnlyList<ProcessSample> Sample()
    {
        int size = 1 << 20;
        while (true)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, buffer, size, out int needed);
                if (status == StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + (64 << 10));
                    continue;
                }
                if (status != 0) throw new Win32Exception($"NtQuerySystemInformation failed (0x{status:X8})");
                return Parse(buffer);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    // SYSTEM_PROCESS_INFORMATION field offsets on 64-bit Windows.
    private static List<ProcessSample> Parse(IntPtr buffer)
    {
        var list = new List<ProcessSample>(400);
        IntPtr p = buffer;
        while (true)
        {
            int next = Marshal.ReadInt32(p, 0);
            int threads = Marshal.ReadInt32(p, 4);
            long privateWs = Marshal.ReadInt64(p, 8);
            long createTime = Marshal.ReadInt64(p, 32);
            long user = Marshal.ReadInt64(p, 40);
            long kernel = Marshal.ReadInt64(p, 48);
            ushort nameBytes = (ushort)Marshal.ReadInt16(p, 56);
            IntPtr nameBuf = Marshal.ReadIntPtr(p, 64);
            int pid = (int)Marshal.ReadInt64(p, 80);
            int parent = (int)Marshal.ReadInt64(p, 88);
            int handles = Marshal.ReadInt32(p, 96);
            int session = Marshal.ReadInt32(p, 100);
            long workingSet = Marshal.ReadInt64(p, 144);

            string name = nameBuf != IntPtr.Zero && nameBytes > 0
                ? Marshal.PtrToStringUni(nameBuf, nameBytes / 2)
                : pid == 0 ? "System Idle Process" : "System";

            list.Add(new ProcessSample(pid, parent, name, createTime, user + kernel, privateWs, workingSet, threads, handles, session));
            if (next == 0) break;
            p += next;
        }
        return list;
    }

    public string? GetImagePath(int pid)
    {
        if (pid <= 4) return null;
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int len = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString(0, len) : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    /// <summary>Cached per process instance (path never changes during a process's life).</summary>
    public string? GetImagePathCached(ProcessSample p)
    {
        if (_paths.TryGetValue(p.Key, out var path)) return path;
        return _paths[p.Key] = GetImagePath(p.Pid);
    }

    public bool IsCritical(int pid, string name)
    {
        if (pid <= 4 || CriticalNames.Contains(name)) return true;
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            return IsProcessCritical(h, out bool critical) && critical;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    public EndOutcome End(ProcessSample process, bool tree) => End(process.Pid, process.CreateTime, process.Name, tree);

    public EndOutcome End(int pid, long createTime, string name, bool tree)
    {
        var process = new { Pid = pid, CreateTime = createTime, Name = name };
        if (process.Pid == Environment.ProcessId)
            return new(EndResult.IsSelf, "That's PcWorkbench itself. Use Exit in the tray menu instead.");
        if (IsCritical(process.Pid, process.Name))
            return new(EndResult.Protected, $"{process.Name} is a critical Windows process. Ending it would crash or sign out Windows, so PcWorkbench won't do it.");

        Process target;
        try
        {
            target = Process.GetProcessById(process.Pid);
        }
        catch (ArgumentException)
        {
            return new(EndResult.NotRunning, $"{process.Name} has already closed.");
        }

        using (target)
        {
            // Same PID but a different start time means the original closed and Windows reused its number.
            if (StartTimeOf(process.Pid) is long start && start != process.CreateTime)
                return new(EndResult.NotRunning, $"{process.Name} has already closed.");
            try
            {
                target.Kill(entireProcessTree: tree);
                target.WaitForExit(3000);
                return new(EndResult.Ended, $"{process.Name} was ended.");
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 5)
            {
                return new(EndResult.AccessDenied, $"Windows denied access to {process.Name}. It belongs to another user or to Windows; restart PcWorkbench as administrator to end it.");
            }
            catch (InvalidOperationException)
            {
                return new(EndResult.NotRunning, $"{process.Name} has already closed.");
            }
            catch (Exception e) when (e is Win32Exception or AggregateException)
            {
                return new(EndResult.Failed, $"Couldn't end {process.Name}: {e.Message}");
            }
        }
    }

    private static long? StartTimeOf(int pid)
    {
        IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            return GetProcessTimes(h, out long created, out _, out _, out _) ? created : null;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessCritical(IntPtr process, out bool critical);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
}

/// <summary>Turns CPU-time totals from two samples into a percentage of the whole machine (like Task Manager).</summary>
public sealed class CpuUsageTracker
{
    private Dictionary<(int, long), long> _last = [];
    private long _lastTimestamp;

    public Dictionary<(int, long), double> Update(IReadOnlyList<ProcessSample> samples, long timestamp100ns, int logicalCpus)
    {
        var result = new Dictionary<(int, long), double>(samples.Count);
        long elapsed = timestamp100ns - _lastTimestamp;
        bool hasPrevious = _lastTimestamp != 0 && elapsed > 0;
        var now = new Dictionary<(int, long), long>(samples.Count);
        foreach (var s in samples)
        {
            now[s.Key] = s.CpuTime100ns;
            double pct = 0;
            if (hasPrevious && s.Pid != 0 && _last.TryGetValue(s.Key, out long before))
                pct = Math.Clamp((s.CpuTime100ns - before) * 100.0 / (elapsed * (double)logicalCpus), 0, 100);
            result[s.Key] = pct;
        }
        _last = now;
        _lastTimestamp = timestamp100ns;
        return result;
    }
}
