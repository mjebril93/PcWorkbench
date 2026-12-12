using PcWorkbench.Core.Games;

namespace PcWorkbench.Core.Tests;

/// <summary>Game session reports, on sample data. Nothing here reads the real PC's games or sensors.</summary>
public class GameTests
{
    private static readonly GameCatalog Catalog = new(
        [@"C:\Games\Indie\Indie.exe"],
        [@"D:\SteamLibrary\steamapps\common", @"C:\XboxGames"]);

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", true)]
    [InlineData(@"d:\steamlibrary\STEAMAPPS\common\Game\game.exe", true)]
    [InlineData(@"C:\Games\Indie\Indie.exe", true)]
    [InlineData(@"C:\XboxGames\Forza\Content\ForzaHorizon5.exe", true)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Game\UnityCrashHandler64.exe", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Game\EasyAntiCheat_Setup.exe", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Game\Launcher.exe", false)]
    [InlineData(@"C:\Program Files\App\app.exe", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\commonX\game.exe", false)]
    public void Known_games(string path, bool known) => Assert.Equal(known, Catalog.IsKnown(path));

    [Fact]
    public void Users_lists_win()
    {
        string game = @"D:\SteamLibrary\steamapps\common\Game\game.exe", tool = @"C:\Tools\Emulator\emu.exe";
        Assert.Equal(GameCatalog.Verdict.NotGame, Catalog.Decide(game, [], [game.ToUpperInvariant()]));
        Assert.Equal(GameCatalog.Verdict.Game, Catalog.Decide(tool, [tool], []));
        Assert.Equal(GameCatalog.Verdict.MaybeIfBusy, Catalog.Decide(tool, [], []));
        Assert.Equal(GameCatalog.Verdict.NotGame, Catalog.Decide(@"C:\Program Files\Google\Chrome\Application\chrome.exe", [], []));
        Assert.False(GameCatalog.MayAutoDetect(@"C:\Windows\System32\dwm.exe", @"C:\Windows"));
    }

    [Fact]
    public void Steam_and_epic_lists()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0" { "path"		"C:\\Program Files (x86)\\Steam" "label" "" }
                "1" { "path"		"D:\\SteamLibrary" }
            }
            """;
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"], GameCatalog.ParseSteamLibraries(vdf));
        Assert.Equal(@"C:\Program Files\Epic Games\Fortnite", GameCatalog.ParseEpicManifest("""{ "DisplayName": "Fortnite", "InstallLocation": "C:\\Program Files\\Epic Games\\Fortnite" }"""));
        Assert.Null(GameCatalog.ParseEpicManifest("not json"));
    }

    [Theory]
    [InlineData(@"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", "Cyberpunk 2077")]
    [InlineData(@"C:\XboxGames\Forza Horizon 5\Content\ForzaHorizon5.exe", "Forza Horizon 5")]
    [InlineData(@"C:\Nowhere\DriveBeyondHorizons-Win64-Shipping.exe", "Drive Beyond Horizons")]
    public void Friendly_names(string path, string name) => Assert.Equal(name, GameCatalog.FriendlyName(path));

    // ---- detection

    private static GameCatalog.Verdict Decide(string p) => Catalog.Decide(p, [], []);

    [Fact]
    public void Known_game_in_front_starts_right_away()
    {
        var d = new GameDetector();
        var start = d.Observe(DateTime.Now, new ForegroundApp(42, @"C:\Games\Indie\Indie.exe", false), Decide, null);
        Assert.Equal(new GameStart(42, @"C:\Games\Indie\Indie.exe", false), start);
    }

    [Fact]
    public void Unknown_full_screen_program_needs_two_busy_minutes()
    {
        var d = new GameDetector();
        var t = new DateTime(2026, 12, 12, 20, 0, 0);
        var app = new ForegroundApp(7, @"C:\Emulators\emu.exe", true);
        GameStart? start = null;
        int ticks = 0;
        for (; ticks < 200 && start is null; ticks++)
        {
            t = t.AddSeconds(2);
            float load = ticks % 10 == 5 ? 10 : 80;   // the odd dip (loading) doesn't count but doesn't reset
            start = d.Observe(t, app, Decide, load);
        }
        Assert.NotNull(start);
        Assert.True(start!.Auto);
        Assert.InRange(ticks, 60, 75);   // about 2 busy minutes at 2-second ticks
    }

    [Fact]
    public void Windowed_or_idle_or_switching_doesnt_start()
    {
        var d = new GameDetector();
        var t = new DateTime(2026, 12, 12, 20, 0, 0);
        for (int i = 0; i < 100; i++)
        {
            t = t.AddSeconds(2);
            Assert.Null(d.Observe(t, new ForegroundApp(7, @"C:\Emulators\emu.exe", FullScreen: false), Decide, 90));
            Assert.Null(d.Observe(t, new ForegroundApp(8, @"C:\Tools\viewer.exe", FullScreen: true), Decide, 5));
        }
        // Alternating between two full-screen programs keeps restarting the clock.
        for (int i = 0; i < 100; i++)
        {
            t = t.AddSeconds(2);
            Assert.Null(d.Observe(t, new ForegroundApp(10 + i % 2, $@"C:\Tools\app{i % 2}.exe", true), Decide, 90));
        }
    }

    // ---- frames

    [Fact]
    public void Frame_stats_average_lows_and_stutters()
    {
        var f = new FrameStats();
        for (int i = 0; i < 990; i++) f.Add(1000.0 / 60);   // 60 FPS
        for (int i = 0; i < 10; i++) f.Add(100);            // 10 hitches of 100 ms
        Assert.Equal(1000, f.Frames);
        Assert.Equal(1000 / ((990 * 1000.0 / 60 + 1000) / 1000), f.AverageFps!.Value, 3);
        Assert.InRange(f.LowFps!.Value, 9.5, 10.5);          // the slowest 1% is the 100 ms frames
        Assert.Equal(10, f.Stutters);
    }

    [Fact]
    public void Smooth_frames_have_no_stutters_and_need_enough_frames()
    {
        var f = new FrameStats();
        for (int i = 0; i < 50; i++) f.Add(7);
        Assert.Null(f.LowFps);
        for (int i = 0; i < 1000; i++) f.Add(i % 2 == 0 ? 6.5 : 7.5);
        Assert.Equal(0, f.Stutters);
        Assert.InRange(f.LowFps!.Value, 130, 134);
    }

    // ---- reports

    private static List<GameSample> Session(int minutes, Func<int, (float cpuT, float gpuT, float gpuLoad, float gpuClock)> at, double? fps = 90,
        params BackgroundApp[] background)
    {
        var start = new DateTime(2026, 12, 12, 20, 0, 0);
        return Enumerable.Range(0, minutes * 30).Select(i =>
        {
            var (cpuT, gpuT, gpuLoad, gpuClock) = at(i);
            return new GameSample(start.AddSeconds(i * 2), cpuT, gpuT, 35, gpuLoad, 4500, gpuClock, 60, 170, fps, background);
        }).ToList();
    }

    [Fact]
    public void Hot_graphics_card_that_drops_its_clock_is_throttling()
    {
        // After 10 minutes the card sits at 87 °C and drops from 1900 to 1400 MHz.
        var samples = Session(20, i => i < 300 ? (70f, 78f, 97f, 1900f) : (72f, 87f, 97f, 1400f));
        var r = GameReportBuilder.Build("Game", @"C:\g.exe", false, samples, null, 250);
        Assert.InRange(r.GpuThrottleSeconds, 590, 600);
        Assert.Equal(0, r.CpuThrottleSeconds);
        Assert.True(r.Throttled);
        Assert.Contains(r.Findings, f => f.Contains("slowed itself down for 9 min") || f.Contains("slowed itself down for 10 min"));
        Assert.Contains(r.Findings, f => f.StartsWith("The graphics card was the limit"));
        Assert.Contains("slowed down by heat", GameReportBuilder.Headline(r));
    }

    [Fact]
    public void Hot_but_steady_is_not_throttling()
    {
        var r = GameReportBuilder.Build("Game", @"C:\g.exe", false, Session(10, _ => (75f, 85f, 95f, 1900f)), null, 0);
        Assert.Equal(0, r.GpuThrottleSeconds);
        Assert.Contains(r.Findings, f => f.StartsWith("Ran hot"));
    }

    [Fact]
    public void Report_figures_and_plain_words()
    {
        var frames = new FrameStats();
        for (int i = 0; i < 5000; i++) frames.Add(1000.0 / 72);
        var samples = Session(30, _ => (68f, 74f, 55f, 1800f), fps: 72, new BackgroundApp("chrome.exe", 6), new BackgroundApp("svchost.exe", 0.4));
        var r = GameReportBuilder.Build("Cyberpunk 2077", @"C:\g.exe", true, samples, frames, 600, 0.30, "$");

        Assert.Equal(TimeSpan.FromSeconds(30 * 60 - 2), r.Duration);
        Assert.Equal(72, r.AvgFps!.Value, 0);
        Assert.Equal(68, r.CpuTempMax);
        Assert.Equal(74, r.GpuTempMax);
        Assert.Equal("chrome.exe", Assert.Single(r.Background).Name);   // under 1% isn't listed
        Assert.Equal(
        [
            "Averaged 72 FPS, 1% lows 72 FPS, no stutters.",
            "Stayed cool (peaks: processor 68 °C, graphics card 74 °C), no throttling.",
            "The graphics card was only busy 55% of the time, so the processor, the game itself or a frame limit (V-Sync, FPS cap) held it back.",
            "Chrome used 6% of the processor in the background.",
            $"Used about 600 Wh (≈ ${0.18:0.00}).",
        ], r.Findings);
        Assert.Equal("29 min, 72 FPS (1% low 72), graphics card peaked at 74 °C, no throttling", GameReportBuilder.Headline(r));
        Assert.InRange(r.Chart.Count, 150, 190);   // about one point per 10 seconds
    }

    [Fact]
    public void Long_sessions_keep_the_chart_small()
    {
        var r = GameReportBuilder.Build("Game", @"C:\g.exe", false, Session(300, _ => (60f, 70f, 90f, 1900f)), null, 0);
        Assert.True(r.Chart.Count <= 401);
    }

    [Fact]
    public void Store_keeps_newest_and_forgets_a_program()
    {
        string file = Path.Combine(Path.GetTempPath(), "pcwb-games-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new GameReportStore(file);
            store.Add(new GameReport { Name = "A", Path = @"C:\a.exe", Start = new DateTime(2026, 12, 1) });
            store.Add(new GameReport { Name = "B", Path = @"C:\b.exe", Start = new DateTime(2026, 12, 3) });
            store.Add(new GameReport { Name = "A", Path = @"C:\A.EXE", Start = new DateTime(2026, 12, 2) });
            var again = new GameReportStore(file);
            Assert.Equal(["B", "A", "A"], again.All.Select(r => r.Name));
            again.RemoveProgram(@"c:\a.exe");
            Assert.Equal(["B"], new GameReportStore(file).All.Select(r => r.Name));
        }
        finally
        {
            File.Delete(file);
        }
    }
}
