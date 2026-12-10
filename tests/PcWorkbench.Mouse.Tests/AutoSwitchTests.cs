using PcWorkbench.Mouse.Profiles;

namespace PcWorkbench.Mouse.Tests;

public class AutoSwitchTests
{
    private static readonly string[] Profiles = ["Gaming", "Work"];

    private static AppSettings Settings(string? active = null, string? defaultProfile = null, bool on = true) => new()
    {
        AutoSwitch = on,
        ActiveProfile = active,
        DefaultProfile = defaultProfile,
        AppRules = [new AppRule("Game.exe", "gaming")],
    };

    [Theory]
    [InlineData("game")]
    [InlineData("GAME")]
    [InlineData("game.exe")]
    public void Rule_MatchesIgnoringCaseAndExe(string process) =>
        Assert.Equal("Gaming", AutoSwitch.Decide(process, Settings(), Profiles));

    [Fact]
    public void Off_DoesNothing() => Assert.Null(AutoSwitch.Decide("game", Settings(on: false), Profiles));

    [Fact]
    public void AlreadyActive_DoesNothing() => Assert.Null(AutoSwitch.Decide("game", Settings(active: "Gaming"), Profiles));

    [Fact]
    public void NoRule_NoDefault_DoesNothing() => Assert.Null(AutoSwitch.Decide("notepad", Settings(active: "Gaming"), Profiles));

    [Fact]
    public void NoRule_UsesDefault() =>
        Assert.Equal("Work", AutoSwitch.Decide("notepad", Settings(active: "Gaming", defaultProfile: "Work"), Profiles));

    [Fact]
    public void DeletedProfile_DoesNothing() => Assert.Null(AutoSwitch.Decide("game", Settings(), ["Work"]));

    [Theory]
    [InlineData(null, "Gaming")]
    [InlineData("Gaming", "Work")]
    [InlineData("work", "Gaming")]
    [InlineData("Deleted", "Gaming")]
    public void Next_CyclesAndWraps(string? active, string expected) => Assert.Equal(expected, AutoSwitch.Next(Profiles, active));

    [Fact]
    public void Next_NoProfiles_IsNull() => Assert.Null(AutoSwitch.Next([], null));

    [Fact]
    public void Validate_Good() => Assert.Empty(AutoSwitch.Validate(Settings(defaultProfile: "Work") with { CycleHotkey = "Ctrl+Alt+P" }, Profiles));

    [Fact]
    public void Validate_FindsProblems()
    {
        var settings = new AppSettings
        {
            AppRules = [new AppRule("", "Gaming"), new AppRule("a", "Gaming"), new AppRule("A.exe", "Missing")],
            DefaultProfile = "Nope",
            CycleHotkey = "P",
        };

        var errors = AutoSwitch.Validate(settings, Profiles);

        Assert.Equal(5, errors.Count); // empty app, duplicate app, missing profile, bad default, bad hotkey
    }
}
