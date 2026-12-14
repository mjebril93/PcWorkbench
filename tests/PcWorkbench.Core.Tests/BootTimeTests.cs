using PcWorkbench.Core.Boot;

namespace PcWorkbench.Core.Tests;

public class BootTimeTests
{
    private const string Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    private static string Event(int id, DateTime loggedUtc, params (string Name, string Value)[] data) => $"""
        <Event xmlns="{Ns}">
          <System>
            <Provider Name="Microsoft-Windows-Diagnostics-Performance" Guid="{"{"}CFC18EC0-96B1-4EBA-961B-622CAEE05B0A{"}"}" />
            <EventID>{id}</EventID>
            <TimeCreated SystemTime="{loggedUtc:yyyy-MM-ddTHH:mm:ss.fffffff}Z" />
            <Channel>Microsoft-Windows-Diagnostics-Performance/Operational</Channel>
          </System>
          <EventData>
            {string.Concat(data.Select(d => $"<Data Name=\"{d.Name}\">{d.Value}</Data>"))}
          </EventData>
        </Event>
        """;

    private static string Boot(DateTime startUtc, int totalMs, int desktopMs, bool afterUpdate = false) =>
        Event(100, startUtc.AddMinutes(3),
            ("BootTsVersion", "2"), ("BootStartTime", startUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff") + "Z"),
            ("BootEndTime", startUtc.AddMilliseconds(totalMs).ToString("yyyy-MM-ddTHH:mm:ss.fffffff") + "Z"),
            ("BootTime", totalMs.ToString()), ("MainPathBootTime", desktopMs.ToString()), ("BootPostBootTime", (totalMs - desktopMs).ToString()),
            ("BootIsRebootAfterInstall", afterUpdate ? "true" : "false"), ("BootNumStartupApps", "14"), ("UserLogonWaitDuration", "5123"));

    private static string Slow(int id, DateTime startUtc, string name, string friendly, int total, int delay) =>
        Event(id, startUtc.AddMinutes(3),
            ("BootTsVersion", "2"), ("BootStartTime", startUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff") + "Z"),
            ("Name", name), ("FriendlyName", friendly), ("Version", "1.0"), ("TotalTime", total.ToString()), ("DegradationTime", delay.ToString()));

    private static readonly DateTime Day = new(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Reads_a_start_and_its_measurements()
    {
        var b = Assert.IsType<BootRecord>(BootLogParser.Parse(Boot(Day, 38_400, 21_000)));
        Assert.Equal(Day.ToLocalTime(), b.Start);
        Assert.Equal(38_400, b.TotalMs);
        Assert.Equal(21_000, b.DesktopMs);
        Assert.False(b.AfterUpdate);
        Assert.Equal(14, b.StartupApps);
        Assert.True(Assert.IsType<BootRecord>(BootLogParser.Parse(Boot(Day, 90_000, 60_000, afterUpdate: true))).AfterUpdate);
    }

    [Theory]
    [InlineData(101, SlowdownKind.App)]
    [InlineData(102, SlowdownKind.Driver)]
    [InlineData(103, SlowdownKind.Service)]
    [InlineData(109, SlowdownKind.Device)]
    [InlineData(106, SlowdownKind.Windows)]
    public void Reads_what_slowed_a_start_down(int id, SlowdownKind kind)
    {
        var s = Assert.IsType<BootSlowdown>(BootLogParser.Parse(Slow(id, Day, "OneDrive.exe", "Microsoft OneDrive", 4200, 3100)));
        Assert.Equal(kind, s.Kind);
        Assert.Equal("OneDrive.exe", s.Name);
        Assert.Equal("Microsoft OneDrive", s.Friendly);
        Assert.Equal(3100, s.DelayMs);
        Assert.Equal(Day.ToLocalTime(), s.BootStart);
    }

    [Fact]
    public void A_missing_friendly_name_becomes_a_readable_one()
    {
        var s = Assert.IsType<BootSlowdown>(BootLogParser.Parse(Slow(101, Day, "chrome.exe", "", 2000, 1500)));
        Assert.Equal("Google Chrome", s.Friendly);
        Assert.Equal("nvlddmkm.sys", Assert.IsType<BootSlowdown>(BootLogParser.Parse(Slow(102, Day, "nvlddmkm.sys", "", 2000, 1500))).Friendly);
    }

    [Fact]
    public void Unrelated_or_broken_events_are_skipped()
    {
        Assert.Null(BootLogParser.Parse(Event(200, Day, ("ShutdownTime", "5000"))));
        Assert.Null(BootLogParser.Parse(Event(100, Day, ("BootTime", "0"))));
        Assert.Null(BootLogParser.Parse("<not xml"));
    }

    private static BootHistory History(params string[] events) => BootLogParser.FromXml(events);

    [Fact]
    public void Culprits_belong_to_their_own_start()
    {
        var h = History(
            Boot(Day, 30_000, 18_000), Slow(101, Day, "OneDrive.exe", "Microsoft OneDrive", 5000, 4000),
            Boot(Day.AddDays(1), 52_000, 30_000), Slow(102, Day.AddDays(1), "nvlddmkm.sys", "NVIDIA Windows Kernel Mode Driver", 9000, 8000),
            Slow(101, Day.AddDays(1), "OneDrive.exe", "Microsoft OneDrive", 3000, 2000));
        var latest = h.Boots[0];
        Assert.Equal(52_000, latest.TotalMs);
        var mine = BootAnalysis.CulpritsOf(latest, h);
        Assert.Equal(["nvlddmkm.sys", "OneDrive.exe"], mine.Select(s => s.Name));
        Assert.Single(BootAnalysis.CulpritsOf(h.Boots[1], h));
    }

    [Fact]
    public void A_start_much_slower_than_usual_is_flagged_and_an_update_start_is_not()
    {
        var events = new List<string>();
        for (int i = 0; i < 6; i++) events.Add(Boot(Day.AddDays(i), 25_000 + i % 2 * 200, 15_000));
        events.Add(Boot(Day.AddDays(6), 58_000, 31_000));
        events.Add(Slow(101, Day.AddDays(6), "ArmouryCrate.exe", "Armoury Crate", 8000, 6400));
        var h = History([.. events]);
        var last = h.Boots[0];
        double usual = BootAnalysis.UsualBefore(last, h)!.Value;
        Assert.InRange(usual, 25_000, 25_200);
        Assert.True(BootAnalysis.IsClearlySlower(last, usual));
        Assert.Equal("Last start took 58 s (desktop after 31 s), 33 s slower than your usual 25 s. Slowest: Armoury Crate, +6.4 s.",
            BootAnalysis.Headline(h, Day.AddDays(7)));

        var update = History([.. events.Take(6), Boot(Day.AddDays(6), 90_000, 60_000, afterUpdate: true)]);
        Assert.False(BootAnalysis.IsClearlySlower(update.Boots[0], BootAnalysis.UsualBefore(update.Boots[0], update)));
        Assert.Contains("while finishing Windows updates", BootAnalysis.Headline(update, Day.AddDays(7)));
    }

    [Fact]
    public void A_little_slower_is_not_flagged()
    {
        var events = Enumerable.Range(0, 5).Select(i => Boot(Day.AddDays(i), 20_000, 12_000)).ToList();
        events.Add(Boot(Day.AddDays(5), 28_000, 15_000));   // 40% slower but only 8 s
        var h = History([.. events]);
        Assert.False(BootAnalysis.IsClearlySlower(h.Boots[0], BootAnalysis.UsualBefore(h.Boots[0], h)));
        Assert.Contains("about your usual 20 s", BootAnalysis.Headline(h, Day.AddDays(6)));
    }

    [Fact]
    public void No_usual_time_until_there_are_three_earlier_starts()
    {
        var h = History(Boot(Day, 20_000, 12_000), Boot(Day.AddDays(1), 21_000, 12_000), Boot(Day.AddDays(2), 60_000, 30_000));
        Assert.Null(BootAnalysis.UsualBefore(h.Boots[0], h));
        Assert.Equal("Last start took 1 min (desktop after 30 s).", BootAnalysis.Headline(h, Day.AddDays(3)));
    }

    [Fact]
    public void Top_culprits_add_up_over_several_starts()
    {
        var h = History(
            Boot(Day, 30_000, 18_000), Slow(101, Day, "OneDrive.exe", "Microsoft OneDrive", 5000, 4000),
            Boot(Day.AddDays(1), 31_000, 18_000), Slow(101, Day.AddDays(1), "OneDrive.exe", "Microsoft OneDrive", 5000, 3000),
            Slow(103, Day.AddDays(1), "AsusCertService", "Asus Cert Service", 7000, 5000),
            Slow(101, Day.AddDays(1), "tiny.exe", "Tiny", 400, 300));
        var top = BootAnalysis.TopCulprits(h, Day.ToLocalTime().AddDays(-1));
        Assert.Equal(["Microsoft OneDrive", "Asus Cert Service"], top.Select(c => c.Friendly));
        Assert.Equal(2, top[0].Starts);
        Assert.Equal(3500, top[0].AverageDelayMs);
    }

    [Fact]
    public void Trend_compares_this_month_with_the_month_before()
    {
        var now = Day.ToLocalTime();
        var events = new List<string>();
        for (int i = 0; i < 5; i++) events.Add(Boot(Day.AddDays(-45 + i), 25_000, 15_000));
        for (int i = 0; i < 5; i++) events.Add(Boot(Day.AddDays(-10 + i), 38_000, 20_000));
        Assert.Equal("Usual start in the last 30 days: 38 s, slower than the month before (25 s).", BootAnalysis.Trend(History([.. events]), now));
        Assert.Null(BootAnalysis.Trend(BootHistory.Empty, now));
    }

    [Theory]
    [InlineData(6400, "6.4 s")]
    [InlineData(38_400, "38 s")]
    [InlineData(60_000, "1 min")]
    [InlineData(72_000, "1 min 12 s")]
    public void Durations_read_naturally(double ms, string text) => Assert.Equal(text, BootAnalysis.Duration(ms));
}
