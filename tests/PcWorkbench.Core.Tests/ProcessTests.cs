using System.Diagnostics;
using PcWorkbench.Core.Processes;

namespace PcWorkbench.Core.Tests;

public class ProcessServiceTests
{
    private readonly ProcessService _service = new();

    [Fact]
    public void Sample_contains_this_process_with_matching_details()
    {
        using var me = Process.GetCurrentProcess();
        var all = _service.Sample();
        var self = Assert.Single(all, p => p.Pid == me.Id);

        Assert.Equal(me.ProcessName + ".exe", self.Name, ignoreCase: true);
        Assert.InRange(self.Threads, 1, 10_000);
        Assert.True(self.WorkingSet > 0 && self.PrivateWorkingSet > 0);
        Assert.Equal(me.StartTime.ToUniversalTime().ToFileTimeUtc(), self.CreateTime, tolerance: 10_000_000);
        Assert.Contains(all, p => p.Pid == 4 && p.Name == "System");
        Assert.True(all.Count > 20);
    }

    [Fact]
    public void Image_path_resolves_for_own_process()
    {
        Assert.Equal(Environment.ProcessPath, _service.GetImagePath(Environment.ProcessId), ignoreCase: true);
    }

    [Fact]
    public void Refuses_critical_and_self()
    {
        var all = _service.Sample();
        Assert.Equal(EndResult.Protected, _service.End(all.First(p => p.Pid == 4), tree: false).Result);
        var csrss = all.FirstOrDefault(p => p.Name.Equals("csrss.exe", StringComparison.OrdinalIgnoreCase));
        if (csrss is not null) Assert.Equal(EndResult.Protected, _service.End(csrss, false).Result);
        Assert.Equal(EndResult.IsSelf, _service.End(all.First(p => p.Pid == Environment.ProcessId), false).Result);
    }

    [Fact]
    public void Ends_a_real_process_but_not_a_reused_pid()
    {
        using var child = Process.Start(new ProcessStartInfo("ping", "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var sample = _service.Sample().Single(p => p.Pid == child.Id);

            // Same PID, different start time: must be treated as "not the same process".
            var impostor = sample with { CreateTime = sample.CreateTime - 1 };
            Assert.Equal(EndResult.NotRunning, _service.End(impostor, false).Result);
            Assert.False(child.HasExited);

            Assert.Equal(EndResult.Ended, _service.End(sample, false).Result);
            Assert.True(child.WaitForExit(3000));
            Assert.Equal(EndResult.NotRunning, _service.End(sample, false).Result);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }
}

public class CpuUsageTrackerTests
{
    private static ProcessSample P(int pid, long cpu) => new(pid, 0, "x.exe", 1000 + pid, cpu, 0, 0, 1, 1, 1);

    [Fact]
    public void Computes_share_of_all_cores()
    {
        var t = new CpuUsageTracker();
        var first = t.Update([P(10, 0), P(11, 0)], 10_000_000, logicalCpus: 4);
        Assert.All(first.Values, v => Assert.Equal(0, v));

        // 1 s later: pid 10 used 1 s of CPU (one full core = 25% of 4), pid 11 used 0.2 s (5%).
        var second = t.Update([P(10, 10_000_000), P(11, 2_000_000), P(12, 5_000_000)], 20_000_000, 4);
        Assert.Equal(25, second[(10, 1010)], 3);
        Assert.Equal(5, second[(11, 1011)], 3);
        Assert.Equal(0, second[(12, 1012)]); // new process: no baseline yet
    }
}
