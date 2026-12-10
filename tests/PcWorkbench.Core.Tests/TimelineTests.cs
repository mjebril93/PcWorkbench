using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Tests;

public sealed class TimelineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcwb-timeline-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static readonly DateTime Day = new(2026, 12, 9);

    private static TimelineSample S(int hour, int minute, float cpu, float? temp = 50, float? gpu = 5, params TopProcess[] top) =>
        new(Day.AddHours(hour).AddMinutes(minute), temp, cpu, 40, gpu, 40, 10, 2, top);

    [Fact]
    public void Store_round_trips_and_sorts()
    {
        var store = new TimelineStore(_dir);
        store.Append(S(10, 1, 20, top: new TopProcess("chrome.exe", 12.5, 800)));
        store.Append(S(10, 0, 30));
        var day = store.ReadDay(Day);
        Assert.Equal(2, day.Count);
        Assert.Equal(Day.AddHours(10), day[0].Time);
        Assert.Equal("chrome.exe", day[1].Top[0].Name);
        Assert.Equal(12.5, day[1].Top[0].Cpu);
    }

    [Fact]
    public void Damaged_lines_are_skipped()
    {
        var store = new TimelineStore(_dir);
        store.Append(S(9, 0, 10));
        File.AppendAllText(Path.Combine(_dir, "2026-12-09.jsonl"), "{\"Time\":\"2026-12-09T09:01:00\",\"CpuL"); // power cut mid-write
        store.Append(S(9, 2, 10));
        Assert.Equal(2, store.ReadDay(Day).Count);
    }

    [Fact]
    public void Prune_keeps_seven_days()
    {
        var store = new TimelineStore(_dir);
        for (int i = 0; i < 10; i++) store.Append(S(12, 0, 5) with { Time = Day.AddDays(-i).AddHours(12) });
        Assert.Equal(3, store.Prune(Day));
        var days = store.Days();
        Assert.Equal(TimelineStore.KeepDays, days.Count);
        Assert.Equal(Day, days[0]);
        Assert.Equal(Day.AddDays(-6), days[^1]);
    }

    [Fact]
    public void Missing_day_is_empty() => Assert.Empty(new TimelineStore(_dir).ReadDay(Day));

    [Fact]
    public void PickTop_mixes_cpu_and_memory_without_duplicates()
    {
        var top = TimelineAnalysis.PickTop([
            ("chrome.exe", 30, 1500), ("idle.exe", 0.1, 5), ("game.exe", 50, 4000), ("svchost.exe", 2, 100), ("bigram.exe", 0, 6000),
        ]);
        Assert.Equal(["game.exe", "chrome.exe", "svchost.exe", "bigram.exe"], top.Select(t => t.Name));
    }

    [Fact]
    public void Busy_moments_bridge_short_pauses_and_ignore_blips()
    {
        var day = new List<TimelineSample>
        {
            S(9, 0, 95, top: new TopProcess("blip.exe", 90, 10)), // single busy minute: ignored
            S(14, 0, 80, top: new TopProcess("MsMpEng.exe", 60, 200)),
            S(14, 1, 85, top: new TopProcess("MsMpEng.exe", 70, 200)),
            S(14, 2, 20),                                           // short pause: bridged
            S(14, 3, 75, top: [new TopProcess("MsMpEng.exe", 50, 200), new TopProcess("chrome.exe", 10, 900)]),
            S(20, 0, 30, temp: 88),                                 // hot but not busy
            S(20, 1, 35, temp: 90),
        };
        var moments = TimelineAnalysis.BusyMoments(day);
        Assert.Equal(2, moments.Count);

        var scan = moments[0];
        Assert.Equal(Day.AddHours(14), scan.Start);
        Assert.Equal(Day.AddHours(14).AddMinutes(4), scan.End);
        Assert.Equal("CPU busy", scan.Reason);
        Assert.Equal("MsMpEng.exe", scan.Culprits[0].Name);
        Assert.Equal(60, scan.Culprits[0].Cpu); // (60+70+50)/3 busy minutes

        Assert.Equal("CPU running hot", moments[1].Reason);
        Assert.Equal(90, moments[1].PeakCpuTemp);
    }

    [Fact]
    public void Reason_names_everything_that_happened()
    {
        var day = new[] { S(21, 0, 40, temp: 84, gpu: 97), S(21, 1, 45, temp: 86, gpu: 98) };
        Assert.Equal("Graphics card busy, CPU hot", Assert.Single(TimelineAnalysis.BusyMoments(day)).Reason);
        var both = new[] { S(22, 0, 90, temp: 85), S(22, 1, 95, temp: 88) };
        Assert.Equal("CPU busy and hot", Assert.Single(TimelineAnalysis.BusyMoments(both)).Reason);
    }

    [Fact]
    public void Gpu_heavy_minutes_count_as_busy()
    {
        var day = new[] { S(21, 0, 30, gpu: 97), S(21, 1, 30, gpu: 98) };
        Assert.Equal("Graphics card busy", Assert.Single(TimelineAnalysis.BusyMoments(day)).Reason);
    }

    private static readonly DateTime Now = new(2026, 12, 10, 16, 30, 0);

    [Theory]
    [InlineData("what happened at 3pm", "2026-12-10 15:00")]
    [InlineData("why was it slow at 15:20", "2026-12-10 15:20")]
    [InlineData("around 9 am", "2026-12-10 09:00")]
    [InlineData("at 12am", "2026-12-10 00:00")]
    [InlineData("yesterday 3pm", "2026-12-09 15:00")]
    [InlineData("at 3pm yesterday", "2026-12-09 15:00")]
    [InlineData("at 8pm", "2026-12-09 20:00")] // later than now: means yesterday
    [InlineData("at 17", "2026-12-09 17:00")]
    public void Parses_times(string text, string expected) =>
        Assert.Equal(DateTime.Parse(expected), TimelineAnalysis.ParseTime(text, Now));

    [Theory]
    [InlineData("kill 3 processes")]
    [InlineData("12*37")]
    [InlineData("temps")]
    [InlineData("at 25:00")]
    public void Not_times(string text) => Assert.Null(TimelineAnalysis.ParseTime(text, Now));
}
