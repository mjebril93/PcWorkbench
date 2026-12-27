using PcWorkbench.Core.Games;

namespace PcWorkbench.Core.Tests;

public class GameTrendsTests
{
    private static readonly DateTime Day = new(2026, 12, 20, 20, 0, 0);

    private static GameReport R(int daysAgo, double? fps = 60, float gpu = 70, float load = 80, string? driver = "NVIDIA 560.94", int minutes = 60, params BackgroundApp[] background) =>
        new() { Name = "Racer", Path = @"C:\G\racer.exe", Start = Day.AddDays(-daysAgo), End = Day.AddDays(-daysAgo).AddMinutes(minutes),
            AvgFps = fps, GpuTempAvg = gpu, GpuLoadAvg = load, GraphicsDriver = driver, Background = [.. background] };

    [Fact]
    public void Needs_two_earlier_long_sessions()
    {
        Assert.Null(GameTrends.Compare(R(0), [R(1)]));
        Assert.Null(GameTrends.Compare(R(0), [R(1), R(2, minutes: 4)]));
        Assert.Null(GameTrends.Compare(R(0), [R(1), R(200)]));
        Assert.Null(GameTrends.Compare(R(2), [R(0), R(1)]));   // later ones don't count
        Assert.Null(GameTrends.Compare(R(0, minutes: 4), [R(1), R(2)]));
        var same = GameTrends.Compare(R(0, fps: 58, gpu: 72), [R(1), R(2)]);
        Assert.Equal("About the same as usual.", same!.Text);
        Assert.False(same.IsWorse);
    }

    [Fact]
    public void Slower_after_a_driver_change()
    {
        var t = GameTrends.Compare(R(0, fps: 48, driver: "NVIDIA 572.16"), [R(1, 60), R(2, 61), R(3, 59)])!;
        Assert.True(t.IsWorse);
        Assert.Equal("12 FPS lower than usual (48 instead of 60).", t.Text);
        Assert.Contains("560.94 before, NVIDIA 572.16 now", t.Cause);
    }

    [Fact]
    public void Slower_causes_in_order()
    {
        var busy = GameTrends.Compare(R(0, 48, driver: "NVIDIA 572.16", background: new BackgroundApp("chrome.exe", 12)), [R(1), R(2)])!;
        Assert.Contains("Chrome was using 12%", busy.Cause);
        var hot = R(0, 48);
        hot.GpuThrottleSeconds = 300;
        Assert.StartsWith("Heat slowed it down", GameTrends.Compare(hot, [R(1), R(2)])!.Cause);
        Assert.StartsWith("Nothing else", GameTrends.Compare(R(0, 48), [R(1), R(2)])!.Cause);
        // A program that always runs isn't the reason.
        var b = new BackgroundApp("chrome.exe", 12);
        Assert.StartsWith("Nothing else", GameTrends.Compare(R(0, 48, background: b), [R(1, background: b), R(2, background: b)])!.Cause);
    }

    [Fact]
    public void Hotter()
    {
        var t = GameTrends.Compare(R(0, gpu: 77), [R(1), R(2)])!;
        Assert.True(t.IsWorse);
        Assert.StartsWith("The graphics card ran 7 °C hotter", t.Text);
        var harder = GameTrends.Compare(R(0, gpu: 77, load: 98), [R(1), R(2)])!;
        Assert.False(harder.IsWorse);
        Assert.Contains("working harder", harder.Cause);
        Assert.False(GameTrends.Compare(R(0, fps: 80, gpu: 62), [R(1), R(2)])!.IsWorse);
        Assert.Null(GameTrends.Compare(R(0, fps: null), [R(1, fps: null), R(2, fps: null)])!.Cause);   // no FPS without administrator: heat still compares
    }

    [Theory]
    [InlineData("NVIDIA GeForce GTX 1080", "32.0.15.6094", "NVIDIA 560.94")]
    [InlineData("NVIDIA GeForce RTX 4070", "32.0.15.7216", "NVIDIA 572.16")]
    [InlineData("AMD Radeon RX 6600", "31.0.24002.92", "AMD 31.0.24002.92")]
    [InlineData("Intel(R) UHD Graphics", "31.0.101.2111", "Intel 31.0.101.2111")]
    public void Driver_names(string card, string version, string expected) => Assert.Equal(expected, GamePc.Friendly(card, version));

    [Fact]
    public void Own_names_follow_the_game()
    {
        var folder = new InstalledGame("racer_v2", "Your folder", @"D:\Games\racer_v2", @"D:\Games\racer_v2\racer.exe");
        var names = GameChoices.With(new Dictionary<string, string> { [@"D:\Games\racer_v2\racer.exe"] = "Old", [@"C:\x.exe"] = "X" }, folder, "Racer");
        Assert.Null(GameChoices.ForProgram(new Dictionary<string, string>(), @"C:\a.exe"));
        Assert.Equal(2, names.Count);   // the older choice for the program inside is replaced
        Assert.Equal("Racer", GameChoices.For(names, folder));
        Assert.Equal("Racer", GameChoices.ForProgram(names, @"d:\games\RACER_V2\bin\racer.exe"));
        Assert.Null(GameChoices.ForProgram(names, @"D:\Games\racer_v22\a.exe"));
        Assert.Null(GameChoices.For(GameChoices.With(names, folder, null), folder));
        Assert.Equal("Old", GameChoices.For(new Dictionary<string, string> { [@"D:\Games\racer_v2\racer.exe"] = "Old" }, folder));
    }

    [Fact]
    public void Renaming_keeps_reports_together()
    {
        var store = new GameReportStore(null);
        store.Add(R(1));
        store.Add(R(2));
        store.Rename(p => p.EndsWith("racer.exe"), "My racer");
        Assert.All(store.All, r => Assert.Equal("My racer", r.Name));
    }
}
