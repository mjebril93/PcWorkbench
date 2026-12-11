using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Tests;

public sealed class CoolingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcwb-cooling-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private static TimelineSample Min(DateTime t, float cpuLoad, float cpuTemp, float? gpuLoad = null, float? gpuTemp = null) =>
        new(t, cpuTemp, cpuLoad, gpuTemp, gpuLoad, 40, null, null, []);

    /// <summary>A day with 60 idle minutes at idleTemp and 30 busy minutes at busyTemp.</summary>
    private static List<TimelineSample> Day(DateTime day, float idleTemp, float busyTemp)
    {
        var list = new List<TimelineSample>();
        for (int i = 0; i < 60; i++) list.Add(Min(day.AddMinutes(i), 3, idleTemp, 2, idleTemp - 5));
        for (int i = 0; i < 30; i++) list.Add(Min(day.AddMinutes(100 + i), 80, busyTemp, 95, busyTemp - 5));
        return list;
    }

    private static List<ThermalDay> History(int days, Func<int, (float Idle, float Busy)> temps)
    {
        var start = new DateTime(2026, 1, 1);
        return Enumerable.Range(0, days).Select(i =>
        {
            var (idle, busy) = temps(i);
            return CoolingAnalysis.Summarize(start.AddDays(i), Day(start.AddDays(i), idle, busy));
        }).ToList();
    }

    [Fact]
    public void Summary_takes_median_idle_and_busy_and_ignores_middle_loads()
    {
        var day = new DateTime(2026, 3, 1);
        var minutes = Day(day, 40, 75);
        minutes.Add(Min(day.AddHours(5), 20, 99)); // medium load: not idle, not busy
        var s = CoolingAnalysis.Summarize(day, minutes);
        Assert.Equal(40, s.Cpu.IdleTemp);
        Assert.Equal(75, s.Cpu.BusyTemp);
        Assert.Equal(60, s.Cpu.IdleMinutes);
        Assert.Equal(30, s.Cpu.BusyMinutes);
        Assert.Equal(35f, CoolingAnalysis.Rise(s.Cpu));
    }

    [Fact]
    public void Day_without_enough_busy_time_has_no_rise()
    {
        var day = new DateTime(2026, 3, 1);
        var minutes = Enumerable.Range(0, 60).Select(i => Min(day.AddMinutes(i), 3, 40)).ToList();
        Assert.Null(CoolingAnalysis.Rise(CoolingAnalysis.Summarize(day, minutes).Cpu));
    }

    [Fact]
    public void Learning_until_enough_days()
    {
        var v = CoolingAnalysis.Judge("CPU", History(10, _ => (40, 75)), d => d.Cpu, 90);
        Assert.Equal(CoolingStatus.Learning, v.Status);
        Assert.Contains($"10 of {CoolingAnalysis.DaysNeeded}", v.Title);
    }

    [Fact]
    public void Steady_cooling_is_normal_even_when_the_room_warms_up()
    {
        // Summer: idle and busy both 8 °C warmer, rise unchanged.
        var v = CoolingAnalysis.Judge("CPU", History(30, i => i < 14 ? (40, 75) : (48, 83)), d => d.Cpu, 90);
        Assert.Equal(CoolingStatus.Normal, v.Status);
        Assert.Equal(35f, v.BaselineRise);
        Assert.Equal(35f, v.RecentRise);
    }

    [Fact]
    public void Rise_growing_by_ten_degrees_says_check_cooling()
    {
        var v = CoolingAnalysis.Judge("GPU", History(30, i => i < 14 ? (40, 75) : (40, 85)), d => d.Gpu, 90);
        Assert.Equal(CoolingStatus.CheckCooling, v.Status);
        Assert.Contains("10 °C hotter", v.Title);
        Assert.Contains("dust", v.Text);
    }

    [Fact]
    public void Small_increase_is_watch()
    {
        var v = CoolingAnalysis.Judge("CPU", History(30, i => i < 14 ? (40, 75) : (40, 81)), d => d.Cpu, 95);
        Assert.Equal(CoolingStatus.Watch, v.Status);
    }

    [Fact]
    public void No_readings_at_all_says_no_data()
    {
        var start = new DateTime(2026, 1, 1);
        var days = Enumerable.Range(0, 20).Select(i => new ThermalDay(start.AddDays(i), new DeviceDay(null, 0, null, 0, null), new DeviceDay(null, 0, null, 0, null))).ToList();
        Assert.Equal(CoolingStatus.NoData, CoolingAnalysis.Judge("CPU", days, d => d.Cpu, 90).Status);
    }

    [Fact]
    public void Store_summarizes_finished_timeline_days_once_and_keeps_them()
    {
        var timeline = new TimelineStore(Path.Combine(_dir, "timeline"));
        var today = new DateTime(2026, 5, 10);
        foreach (var d in new[] { today.AddDays(-2), today.AddDays(-1), today })
            foreach (var m in Day(d, 40, 70)) timeline.Append(m);

        var store = new ThermalHistoryStore(Path.Combine(_dir, "thermal.jsonl"));
        Assert.Equal(2, store.UpdateFrom(timeline, today));   // today isn't over yet
        Assert.Equal(0, store.UpdateFrom(timeline, today));   // nothing new
        timeline.DeleteAll();                                  // the Timeline forgets...
        var kept = store.Read();                               // ...the summaries stay
        Assert.Equal(2, kept.Count);
        Assert.Equal(30f, CoolingAnalysis.Rise(kept[0].Cpu));
    }

    [Fact]
    public void Months_average_the_rise()
    {
        var months = CoolingAnalysis.Months(History(40, i => i < 31 ? (40, 75) : (40, 79)));
        Assert.Equal(2, months.Count);
        Assert.Equal(new DateTime(2026, 2, 1), months[0].Month);
        Assert.Equal(39f, months[0].CpuRise);
        Assert.Equal(35f, months[1].CpuRise);
    }
}
