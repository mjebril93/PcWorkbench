using PcWorkbench.Core.Boot;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Timeline;
using PcWorkbench.Core.Weekly;

namespace PcWorkbench.Core.Tests;

/// <summary>The weekly summary, built from made-up weeks.</summary>
public class WeeklySummaryTests
{
    private static readonly DateTime Mon = new(2026, 12, 7);   // a Monday
    private static readonly DateTime Next = Mon.AddDays(7);

    [Theory]
    [InlineData("2026-12-07 00:00", "2026-12-07")]
    [InlineData("2026-12-09 15:30", "2026-12-07")]
    [InlineData("2026-12-13 23:59", "2026-12-07")]   // Sunday still belongs to the week that started Monday
    [InlineData("2026-12-14 08:00", "2026-12-14")]
    public void Weeks_start_on_monday(string now, string start) =>
        Assert.Equal(DateTime.Parse(start), WeeklySummary.WeekStart(DateTime.Parse(now)));

    [Fact]
    public void The_summary_is_due_sunday_evening_once_and_catches_up_only_on_last_week()
    {
        Assert.Equal(Mon.AddDays(-7), WeeklySummary.DueWeek(Mon.AddDays(6).AddHours(18), null));    // Sunday 18:00: last week's, if never shown
        Assert.Null(WeeklySummary.DueWeek(Mon.AddDays(6).AddHours(18), Mon.AddDays(-7)));           // ... but it was shown
        Assert.Equal(Mon, WeeklySummary.DueWeek(Mon.AddDays(6).AddHours(19), Mon.AddDays(-7)));     // Sunday 19:00: this week's
        Assert.Null(WeeklySummary.DueWeek(Mon.AddDays(6).AddHours(21), Mon));                      // shown already
        Assert.Equal(Mon, WeeklySummary.DueWeek(Next.AddDays(2), Mon.AddDays(-21)));               // PC off all weekend: shown Wednesday, once
    }

    [Fact]
    public void Monday_and_tuesday_show_last_week_by_default()
    {
        Assert.Equal(Mon.AddDays(-7), WeeklySummary.DefaultWeek(Mon.AddHours(9)));
        Assert.Equal(Mon.AddDays(-7), WeeklySummary.DefaultWeek(Mon.AddDays(1).AddHours(23)));
        Assert.Equal(Mon, WeeklySummary.DefaultWeek(Mon.AddDays(2)));
    }

    [Fact]
    public void A_quiet_week_is_a_good_week()
    {
        var r = WeeklySummary.Build(Mon, Next, new WeekInputs());
        Assert.Equal("A good week: nothing needs your attention.", r.Headline);
        Assert.Contains(r.Lines, l => l.Text == "No crashes or blue screens.");
        Assert.Contains(r.Lines, l => l.Text == "No games played.");
        Assert.Equal(0, r.ProblemCount);
    }

    [Fact]
    public void Blue_screens_and_check_this_changes_are_problems_first()
    {
        var w = new WeekInputs
        {
            Crashes =
            [
                new CrashRecord { Kind = CrashKind.BlueScreen, Time = Mon.AddDays(2), StopCode = 0x116 },
                new CrashRecord { Kind = CrashKind.BlueScreen, Time = Mon.AddDays(-3), StopCode = 0x116 },   // last week: not counted
            ],
            Changes = [("hosts file: example.com", Verdict.Check), ("Updater", Verdict.WorthALook), ("Steam", Verdict.Normal)],
        };
        var r = WeeklySummary.Build(Mon, Next, w);
        Assert.Equal("2 things worth a look.", r.Headline);
        Assert.Equal(WeekSection.Problems, r.Lines[0].Section);
        Assert.Contains("1 blue screen", r.Lines[0].Text);
        Assert.Equal("Crashes", r.Lines[0].Page);
        Assert.Contains(r.Lines, l => l.IsProblem && l.Text.Contains("\"Check this\": hosts file: example.com"));
        Assert.Contains(r.Lines, l => !l.IsProblem && l.Text == "Sentinel marked 1 change \"Worth a look\".");
    }

    [Fact]
    public void A_few_app_crashes_are_mentioned_but_one_app_failing_often_is_a_problem()
    {
        CrashRecord App(string app, int day) => new() { Kind = CrashKind.AppCrash, Time = Mon.AddDays(day), App = app };
        var few = WeeklySummary.Build(Mon, Next, new WeekInputs { Crashes = [App("steam.exe", 1), App("chrome.exe", 2)] });
        Assert.Equal(0, few.ProblemCount);
        Assert.Contains(few.Lines, l => l.Text.StartsWith("No blue screens. 2 app crashes or freezes"));

        var often = WeeklySummary.Build(Mon, Next, new WeekInputs { Crashes = [App("chrome.exe", 1), App("chrome.exe", 2), App("chrome.exe", 3)] });
        Assert.Equal(1, often.ProblemCount);
        Assert.StartsWith("One thing worth a look: no blue screens. 3 app crashes or freezes, most often Google Chrome (3×).", often.Headline);
    }

    [Fact]
    public void Hardware_power_games_and_start_up_lines()
    {
        var minutes = Enumerable.Range(0, 600).Select(i => new TimelineSample(Mon.AddHours(10).AddMinutes(i), i == 300 ? 88 : 55, i < 60 ? 95 : 10, i == 400 ? 79 : 60, 20, 50, null, null, []))
            .ToList();
        var w = new WeekInputs
        {
            Minutes = minutes,
            Drives = [("C:", 20L << 30, 500L << 30), ("D:", 900L << 30, 1000L << 30)],
            Energy = [new DayEnergy { Date = "2026-12-08", IdleWh = 500, WorkingWh = 700, GamingWh = 800 }, new DayEnergy { Date = "2026-12-01", IdleWh = 9999 }],
            Price = 0.30, Currency = "$",
            Games =
            [
                new GameReport { Name = "Cyberpunk 2077", Path = "c.exe", Start = Mon.AddDays(1).AddHours(20), End = Mon.AddDays(1).AddHours(22), AvgFps = 70 },
                new GameReport { Name = "Cyberpunk 2077", Path = "c.exe", Start = Mon.AddDays(3).AddHours(20), End = Mon.AddDays(3).AddHours(21), AvgFps = 64 },
                new GameReport { Name = "Rocket League", Path = "r.exe", Start = Mon.AddDays(4).AddHours(20), End = Mon.AddDays(4).AddHours(20.5) },
            ],
            Boot = new BootHistory(
                [.. Enumerable.Range(1, 5).Select(i => new BootRecord(Mon.AddDays(-7 - i), 25_000, 15_000, false, 5)),
                 .. Enumerable.Range(0, 5).Select(i => new BootRecord(Mon.AddDays(i).AddHours(8), 45_000, 30_000, false, 5))], []),
        };
        var r = WeeklySummary.Build(Mon, Next, w);
        string Line(WeekSection s, string start) => Assert.Single(r.Lines, l => l.Section == s && l.Text.StartsWith(start)).Text;

        Assert.Equal("Hottest: processor 88 °C (Mon 15:00), graphics card 79 °C (Mon 16:40).", Line(WeekSection.Hardware, "Hottest"));
        Assert.Equal("Processor 19% busy on average, very busy for 1 h in total.", Line(WeekSection.Hardware, "Processor"));
        Assert.Contains(r.Lines, l => l.IsProblem && l.Text.StartsWith("Drive C: is nearly full"));
        Assert.DoesNotContain(r.Lines, l => l.Text.Contains("Drive D:"));
        Assert.Equal("Electricity: about 2.0 kWh, about $0.60.", Line(WeekSection.PowerAndGames, "Electricity").Replace("2 kWh", "2.0 kWh"));
        Assert.Equal("3 game sessions, 3 h 30 min in all. Most played: Cyberpunk 2077, 67 FPS on average.", Line(WeekSection.PowerAndGames, "3 game"));
        Assert.Equal("Usual start-up: 45 s, slower than the weeks before (25 s).", Line(WeekSection.StartUp, "Usual"));
        Assert.Equal("Switched on for about 10 h (while PcWorkbench was running).", Line(WeekSection.StartUp, "Switched"));
        Assert.Equal("2 things worth a look.", r.Headline);
    }

    [Fact]
    public void A_past_week_says_that_week_and_ends_on_sunday()
    {
        var crash = new CrashRecord { Kind = CrashKind.BlueScreen, Time = Mon.AddDays(1), StopCode = 0x116 };
        var past = WeeklySummary.Build(Mon, Next, new WeekInputs { Crashes = [crash], Now = Next.AddDays(1) });
        Assert.Contains("that week", past.Lines[0].Text);
        Assert.Equal("Mon 7 Dec – Sun 13 Dec", past.Range);
        var current = WeeklySummary.Build(Mon, Next, new WeekInputs { Crashes = [crash], Now = Mon.AddDays(3) });
        Assert.Contains("this week", current.Lines[0].Text);
    }

    [Fact]
    public void Without_a_price_it_says_where_to_set_one()
    {
        var r = WeeklySummary.Build(Mon, Next, new WeekInputs { Energy = [new DayEnergy { Date = "2026-12-08", IdleWh = 400 }] });
        Assert.Contains(r.Lines, l => l.Text == "Electricity: about 400 Wh (set your price on Power and cost to see the cost).");
    }

    [Theory]
    [InlineData(45, "45 min")]
    [InlineData(120, "2 h")]
    [InlineData(150, "2 h 30 min")]
    [InlineData(755, "12 h")]
    public void Hours(int minutes, string text) => Assert.Equal(text, WeeklySummary.Hours(minutes));
}
