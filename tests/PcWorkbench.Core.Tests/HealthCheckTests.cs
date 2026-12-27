using PcWorkbench.Core.AppUpdates;
using PcWorkbench.Core.Boot;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Drives;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Health;
using PcWorkbench.Core.Sentinel;

namespace PcWorkbench.Core.Tests;

public class HealthCheckTests
{
    private const long Gb = 1L << 30;
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0);

    private static DriveHealth Drive(DriveHealthState state, int? wear = null) =>
        new("0", "Test SSD", "SSD", "NVMe", 1000 * Gb, null, state, null, null, null, wear, null, null, null, null);

    [Theory]
    [InlineData(200, 1000, SpaceLevel.Ok)]
    [InlineData(80, 1000, SpaceLevel.Low)]
    [InlineData(30, 1000, SpaceLevel.Critical)]
    [InlineData(300, 4000, SpaceLevel.Ok)]      // 7%, but plenty of room
    [InlineData(4, 60, SpaceLevel.Critical)]
    [InlineData(1, 8, SpaceLevel.Ok)]           // recovery-sized partition
    public void Nearly_full(long free, long total, SpaceLevel level) => Assert.Equal(level, LowSpace.Level(free * Gb, total * Gb));

    [Fact]
    public void Most_important_comes_first_and_the_headline_counts()
    {
        var r = HealthRules.Report(
        [
            HealthRules.Junk(12 * Gb), HealthRules.AppUpdates([]), HealthRules.NotChecked("Drivers", "took too long to answer."),
            .. HealthRules.Space([("D:", 20 * Gb, 1000 * Gb)], "C:"), .. HealthRules.Drives([Drive(DriveHealthState.Unhealthy)]),
        ], Now);
        Assert.Equal(["Drive health", "Free space", "Junk", "Drivers", "App updates"], r.Findings.Select(f => f.Area));
        Assert.Equal("2 things need your attention, and 1 more is worth a look.", r.Headline);
        Assert.Equal("Your PC looks healthy.", HealthRules.Report([HealthRules.Junk(0)], Now).Headline);
        Assert.Equal("Nothing wrong in what could be checked.", HealthRules.Report([HealthRules.NotChecked("Drivers", "x")], Now).Headline);
    }

    [Fact]
    public void Drives_wearing_out()
    {
        Assert.Equal(HealthLevel.Good, HealthRules.Drives([Drive(DriveHealthState.Healthy, 20)]).Single().Level);
        Assert.Equal(HealthLevel.Look, HealthRules.Drives([Drive(DriveHealthState.Healthy, 75)]).Single().Level);
        Assert.Equal(HealthLevel.Act, HealthRules.Drives([Drive(DriveHealthState.Healthy, 95)]).Single().Level);
        Assert.Equal(HealthLevel.NotChecked, HealthRules.Drives([]).Single().Level);
    }

    [Fact]
    public void A_few_app_crashes_are_fine_repeated_ones_and_blue_screens_arent()
    {
        CrashRecord App(string a) => new() { Kind = CrashKind.AppCrash, Time = Now, App = a };
        Assert.Equal(HealthLevel.Good, HealthRules.Crashes([App("a.exe"), App("b.exe")], null).Level);
        Assert.Equal(HealthLevel.Look, HealthRules.Crashes([App("a.exe"), App("a.exe"), App("a.exe")], null).Level);
        Assert.Equal(HealthLevel.Act, HealthRules.Crashes([new() { Kind = CrashKind.BlueScreen, Time = Now, StopCode = 0x116 }], null).Level);
    }

    [Fact]
    public void Heat_uses_the_users_limits()
    {
        Assert.Equal(HealthLevel.Good, HealthRules.Heat(new(60, null, null, null), 85, 85).Level);
        Assert.Contains("86", HealthRules.Heat(new(86, null, null, null), 85, 85).Text);
        Assert.Equal(HealthLevel.NotChecked, HealthRules.Heat(new(null, null, null, null), 85, 85).Level);
    }

    [Fact]
    public void Slow_starts_and_changes()
    {
        BootHistory H(params double[] seconds) => new(seconds.Select((s, i) => new BootRecord(Now.AddDays(-i), s * 1000, s * 500, false, 5)).ToList(), []);
        Assert.Equal(HealthLevel.Look, HealthRules.StartUp(H(70, 30, 30, 30), Now).Level);
        Assert.Equal(HealthLevel.Good, HealthRules.StartUp(H(31, 30, 30, 30), Now).Level);
        Assert.Equal(HealthLevel.Act, HealthRules.Changes([("Odd", Verdict.Check)]).Level);
        Assert.Equal(HealthLevel.Good, HealthRules.Changes([]).Level);
        Assert.Equal(HealthLevel.Look, HealthRules.AppUpdates([new AppUpgrade("A", "a.a", "1", "2", "winget")]).Level);
        Assert.Null(HealthRules.Uptime(TimeSpan.FromDays(3)));
        Assert.NotNull(HealthRules.Uptime(TimeSpan.FromDays(20)));
    }
}
