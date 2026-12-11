using PcWorkbench.Core.Energy;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Tests;

/// <summary>Power and electricity cost, on sample minutes. Nothing here reads the real PC.</summary>
public class EnergyTests
{
    private static TimelineSample Sample(DateTime t, float? cpuLoad, float? gpuLoad, float? cpuW = null, float? gpuW = null, params TopProcess[] top) =>
        new(t, 50, cpuLoad, 50, gpuLoad, 40, null, null, top, cpuW, gpuW);

    private static readonly DateTime T = new(2026, 12, 10, 20, 0, 0);

    [Theory]
    [InlineData(5f, 2f, Activity.Idle)]
    [InlineData(30f, 5f, Activity.Working)]
    [InlineData(5f, 20f, Activity.Working)]
    [InlineData(25f, 85f, Activity.Gaming)]
    [InlineData(null, null, Activity.Idle)]
    public void Activities(float? cpu, float? gpu, Activity expected) => Assert.Equal(expected, EnergyModel.Classify(cpu, gpu));

    [Fact]
    public void Measured_desktop_minute_adds_the_rest_and_supply_losses()
    {
        var setup = new PowerSetup(IsLaptop: false, RestOfPcWatts: 35, MonitorWatts: 25);
        var m = EnergyModel.Minute(Sample(T, 30, 90, cpuW: 60, gpuW: 170), setup);
        Assert.True(m.Measured);
        Assert.Equal(Activity.Gaming, m.Activity);
        Assert.Equal(Math.Round((60 + 170 + 35) / 0.87 + 25, 1), m.Watts);
        Assert.Equal(m.Watts / 60, m.Wh, 6);
    }

    [Fact]
    public void Without_sensors_it_estimates_from_load()
    {
        var setup = new PowerSetup(IsLaptop: false);
        var idle = EnergyModel.Minute(Sample(T, 3, 1), setup);
        var busy = EnergyModel.Minute(Sample(T, 100, 1), setup);
        Assert.False(idle.Measured);
        Assert.InRange(idle.Watts, 55, 75);     // a quiet desktop is roughly 60 W at the wall
        Assert.True(busy.Watts > idle.Watts + 50);
    }

    [Fact]
    public void Laptop_on_battery_uses_the_battery_reading()
    {
        var m = EnergyModel.Minute(Sample(T, 10, 0), new PowerSetup(IsLaptop: true), batteryWatts: 14.2);
        Assert.True(m.Measured);
        Assert.Equal(14.2, m.Watts);
    }

    [Fact]
    public void Out_of_range_sensor_values_are_ignored()
    {
        var m = EnergyModel.Minute(Sample(T, 10, 0, cpuW: 65000), new PowerSetup(false));
        Assert.True(m.Watts < 200);
    }

    [Fact]
    public void Processor_power_is_shared_by_cpu_use()
    {
        var m = EnergyModel.Minute(Sample(T, 40, 0, cpuW: 87, gpuW: 10, new TopProcess("chrome.exe", 30, 500), new TopProcess("game.exe", 10, 900)),
            new PowerSetup(false));
        var chrome = m.Programs.Single(p => p.Name == "chrome.exe").Wh;
        var game = m.Programs.Single(p => p.Name == "game.exe").Wh;
        Assert.Equal(87 * 0.75 / 0.87 / 60, chrome, 6);
        Assert.Equal(chrome / 3, game, 6);
    }

    [Fact]
    public void Days_add_up_by_activity_and_keep_the_biggest_programs()
    {
        var day = new DayEnergy { Date = "2026-12-10" };
        day.Add(new MinuteEnergy(T, 120, Activity.Idle, true, []));
        day.Add(new MinuteEnergy(T, 300, Activity.Gaming, false, [("game.exe", 2.0)]));
        for (int i = 0; i < 40; i++) day.Add(new MinuteEnergy(T, 60, Activity.Working, true, [($"app{i}.exe", 0.01 * i)]));
        Assert.Equal(42, day.Minutes);
        Assert.Equal(41, day.MeasuredMinutes);
        Assert.Equal(2, day.IdleWh, 6);
        Assert.Equal(5, day.GamingWh, 6);
        Assert.Equal(40, day.WorkingWh, 6);
        Assert.True(day.Programs.Count <= 30);
        Assert.Contains("game.exe", day.Programs.Keys);
    }

    [Fact]
    public void Store_saves_reloads_and_forgets_after_a_year()
    {
        string file = Path.Combine(Path.GetTempPath(), "pcwb-energy-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new EnergyStore(file);
            store.Add(new MinuteEnergy(new DateTime(2025, 11, 1, 10, 0, 0), 600, Activity.Working, true, [("old.exe", 1)]));
            store.Add(new MinuteEnergy(T, 120, Activity.Idle, true, [("chrome.exe", 1)]));
            store.Add(new MinuteEnergy(T.AddMinutes(1), 120, Activity.Idle, true, [("CHROME.EXE", 1)]));
            store.Save(T);

            var again = new EnergyStore(file);
            var days = again.Days(new DateTime(2020, 1, 1));
            var d = Assert.Single(days);   // the day from over a year ago was dropped
            Assert.Equal("2026-12-10", d.Date);
            Assert.Equal(4, d.TotalWh, 6);
            Assert.Equal(2, d.Programs["chrome.exe"], 6);
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".tmp");
        }
    }

    [Fact]
    public void Damaged_file_starts_fresh()
    {
        string file = Path.Combine(Path.GetTempPath(), "pcwb-energy-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(file, "{ not json");
        try { Assert.Empty(new EnergyStore(file).Days(DateTime.MinValue)); }
        finally { File.Delete(file); }
    }

    private static DayEnergy Day(string date, double idle, double working = 0, double gaming = 0) =>
        new() { Date = date, Minutes = 60, IdleWh = idle, WorkingWh = working, GamingWh = gaming };

    [Fact]
    public void Costs_and_energy_in_plain_words()
    {
        Assert.Equal("350 Wh", EnergySummary.FormatEnergy(350));
        Assert.Equal("1.25 kWh", EnergySummary.FormatEnergy(1250));
        Assert.Equal("18 kWh", EnergySummary.FormatEnergy(18_200));
        Assert.Null(EnergySummary.FormatCost(1000, null, "$"));
        Assert.Equal("$" + 0.3.ToString("0.00"), EnergySummary.FormatCost(1000, 0.30, "$"));
    }

    [Fact]
    public void Month_pace_counts_from_the_first_day_with_data()
    {
        // Tracking started on the 9th; by noon on the 10th, 1.5 days have passed with 3 kWh used.
        var days = new[] { Day("2026-12-09", 2000), Day("2026-12-10", 1000) };
        var pace = EnergySummary.MonthPaceWh(days, new DateTime(2026, 12, 10, 12, 0, 0));
        Assert.Equal(3000 / 1.5 * 31, pace!.Value, 3);
        Assert.Null(EnergySummary.MonthPaceWh([Day("2026-12-10", 1000)], new DateTime(2026, 12, 10, 12, 0, 0)));
    }

    [Fact]
    public void Breakdown_and_top_programs()
    {
        var a = Day("2026-12-09", 100, 300, 600);
        a.Programs["game.exe"] = 50;
        var b = Day("2026-12-10", 100, 100, 0);
        b.Programs["GAME.exe"] = 10;
        b.Programs["chrome.exe"] = 20;
        b.Programs["tiny.exe"] = 0.2;

        var br = EnergySummary.Breakdown([a, b]);
        Assert.Equal(Activity.Gaming, br[0].Activity);
        Assert.Equal(0.5, br[0].Share, 6);
        Assert.Equal(400, br[1].Wh);

        var top = EnergySummary.TopPrograms([a, b]);
        Assert.Equal(2, top.Count);   // tiny.exe is under 1 Wh
        Assert.Equal(60, top[0].Wh);
    }

    [Fact]
    public void Headline()
    {
        var now = new DateTime(2026, 12, 10, 12, 0, 0);
        Assert.StartsWith("No power readings yet", EnergySummary.Headline([], now, 0.3, "$"));
        string text = EnergySummary.Headline([Day("2026-12-09", 2000), Day("2026-12-10", 1000)], now, null, "$");
        Assert.StartsWith("Today about 1", text);
        Assert.Contains("This month so far 3", text);
        Assert.EndsWith("on pace for about 62 kWh.", text);
        Assert.DoesNotContain("≈", text);   // no price set: no costs
        Assert.Contains("≈ $", EnergySummary.Headline([Day("2026-12-09", 2000), Day("2026-12-10", 1000)], now, 0.3, "$"));
    }
}
