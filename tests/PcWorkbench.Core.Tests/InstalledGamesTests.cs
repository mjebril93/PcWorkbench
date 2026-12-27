using PcWorkbench.Core.Games;

namespace PcWorkbench.Core.Tests;

/// <summary>Made-up launcher files and game folders in a scratch folder.</summary>
public sealed class InstalledGamesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pcwb-games-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private string Make(string relative, int bytes = 10)
    {
        string p = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    private static string Acf(string id, string name, string dir, int state = 4, long played = 0) =>
        $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"{state}\"\n\t\"installdir\"\t\t\"{dir}\"\n\t\"LastPlayed\"\t\t\"{played}\"\n\t\"SizeOnDisk\"\t\t\"5000\"\n}}";

    private void SteamGame(string id, string name, string dir, int state = 4, long played = 0)
    {
        Make($@"Steam\steamapps\common\{dir}\{dir}.exe");
        File.WriteAllText(Path.Combine(_dir, $@"Steam\steamapps\appmanifest_{id}.acf"), Acf(id, name, dir, state, played));
    }

    private static GameReport Report(string name, string path, DateTime start) => new() { Name = name, Path = path, Start = start, End = start.AddHours(1) };

    [Fact]
    public void Steam_games_with_name_picture_size_and_last_played()
    {
        SteamGame("10", "Big Adventure: Deluxe", "BigAdventure", played: 1_790_000_000);
        SteamGame("228980", "Steamworks Common Redistributables", "Steamworks Shared");
        SteamGame("20", "Half Downloaded", "Half", state: 2);
        SteamGame("30", "Update Waiting", "Upd", state: 6);
        string picture = Make(@"Steam\appcache\librarycache\10\abc\library_header.jpg");
        File.WriteAllText(Path.Combine(_dir, @"Steam\steamapps\appmanifest_40.acf"), Acf("40", "Folder gone", "Gone"));

        var games = InstalledGames.Scan(new GamePlaces { SteamRoot = Path.Combine(_dir, "Steam") });

        Assert.Equal(["Big Adventure: Deluxe", "Update Waiting"], games.Select(g => g.Name).Order());
        var g = games.First(x => x.Name.StartsWith("Big"));
        Assert.Equal(("Steam", picture, 5000L), (g.Source, g.Image, g.SizeBytes!.Value));
        Assert.EndsWith("BigAdventure.exe", g.Exe);
        Assert.NotNull(g.LastPlayed);
    }

    [Fact]
    public void Epic_games_but_not_the_engine_or_addons()
    {
        var g = InstalledGames.ParseEpicManifest("""{"DisplayName":"Fort","InstallLocation":"C:\\Epic\\Fort","LaunchExecutable":"bin/Fort.exe","InstallSize":123,"AppCategories":["public","games","applications"]}""")!;
        Assert.Equal(("Fort", @"C:\Epic\Fort", @"C:\Epic\Fort\bin\Fort.exe", 123L), (g.Name, g.Folder, g.Exe, g.SizeBytes!.Value));
        Assert.Null(InstalledGames.ParseEpicManifest("""{"DisplayName":"Unreal Engine","InstallLocation":"C:\\Epic\\UE","AppCategories":["public","engines"]}"""));
        Assert.Null(InstalledGames.ParseEpicManifest("{ broken"));
    }

    [Fact]
    public void Folders_of_games_skip_empty_ones_and_look_inside_launcher_folders()
    {
        Make(@"Games\My.Little.Universe.v1.5.0\game.exe");
        Make(@"Games\Only Setup\setup.exe");
        Make(@"Games\Saves\save.dat");
        Make(@"Games\EA Games\Racer\Racer.exe");
        var games = InstalledGames.Scan(new GamePlaces { GameFolders = [(Path.Combine(_dir, "Games"), "Games folder"), (Path.Combine(_dir, "None"), "Xbox")] });
        Assert.Equal(["My Little Universe", "Racer"], games.Select(g => g.Name).Order());
    }

    [Fact]
    public void Your_own_folder_can_hold_many_games_or_be_one()
    {
        string many = Path.GetDirectoryName(Path.GetDirectoryName(Make(@"Mine\One\one.exe")))!;
        Make(@"Mine\Two\bin\two.exe");
        Make(@"Mine\setup.exe");
        string one = Path.GetDirectoryName(Make(@"Solo.v1.2\solo.exe"))!;
        var games = InstalledGames.Scan(new GamePlaces { CustomFolders = [many, one, Path.Combine(_dir, "Unplugged")] });
        Assert.Equal(["One", "Solo", "Two"], games.Select(g => g.Name).Order());
        Assert.All(games, g => Assert.Equal("Your folder", g.Source));
    }

    [Fact]
    public void A_downloads_style_folder_isnt_one_big_game()
    {
        string folder = Path.GetDirectoryName(Make(@"Downloads\some tool.exe"))!;
        Make(@"Downloads\Racer\Racer.exe");
        Assert.Equal(["Racer"], InstalledGames.InCustomFolder(folder, [folder]).Select(g => g.Name));
    }

    [Fact]
    public void Adding_steams_own_folder_doesnt_list_games_twice()
    {
        SteamGame("10", "Alpha", "Alpha");
        string steam = Path.Combine(_dir, "Steam");
        var games = InstalledGames.Scan(new GamePlaces { SteamRoot = steam, CustomFolders = [steam, Path.Combine(steam, @"steamapps\common"), Path.Combine(steam, @"steamapps\common\Alpha")] });
        Assert.Equal("Alpha", Assert.Single(games).Name);
    }

    [Fact]
    public void Whole_drives_and_shared_folders_are_refused()
    {
        Assert.NotNull(InstalledGames.WhyNotFolder(@"C:\"));
        Assert.NotNull(InstalledGames.WhyNotFolder(Environment.GetFolderPath(Environment.SpecialFolder.System)));
        Assert.NotNull(InstalledGames.WhyNotFolder(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + "\\"));
        Assert.NotNull(InstalledGames.WhyNotFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.Null(InstalledGames.WhyNotFolder(_dir));
    }

    [Fact]
    public void Main_program_is_the_largest_near_the_top_that_isnt_a_helper()
    {
        Make(@"G\UnityCrashHandler64.exe", 900);
        string main = Make(@"G\Game.exe", 100);
        Make(@"G\tool.exe", 5);
        Make(@"G\bin\Huge.exe", 5000);
        Assert.Equal(main, InstalledGames.MainProgram(Path.Combine(_dir, "G")));
    }

    [Fact]
    public void Single_programs_only_when_no_found_game_owns_them()
    {
        string inside = Make(@"Games\A\bin\a.exe"), added = Make(@"Elsewhere\mine.exe"), java = Make(@"mc\javaw.exe");
        var games = InstalledGames.Scan(new GamePlaces
        {
            GameFolders = [(Path.Combine(_dir, "Games"), "Games folder")],
            SeenPrograms = [inside, added, java, Path.Combine(_dir, "gone.exe")],
            AddedPrograms = [added],
        });
        Assert.Equal(["Games folder", "Added by you"], games.Select(g => g.Source));
    }

    [Theory]
    [InlineData("Forager", "Forager")]
    [InlineData("FOUNDRY.v0.5.2.14962", "FOUNDRY")]
    [InlineData("Age of Empires IV", "Age of Empires IV")]
    [InlineData("v2", "v2")]
    public void Folder_names(string folder, string name) => Assert.Equal(name, InstalledGames.TidyFolderName(folder));

    [Fact]
    public void Reports_go_to_their_game_and_every_played_program_gets_a_card()
    {
        var a = new InstalledGame("Alpha", "Steam", @"C:\s\Alpha", null);
        var b = new InstalledGame("Beta", "Steam", @"C:\s\Alpha 2", null);
        var day = new DateTime(2026, 12, 1);
        var cards = InstalledGames.WithReports([a, b],
        [
            Report("Alpha", @"c:\s\alpha\bin\a.exe", day), Report("Alpha", @"C:\s\Alpha\a.exe", day.AddDays(2)),
            Report("Gone", @"D:\x\gone.exe", day.AddDays(5)),
        ], _ => false);

        Assert.Equal(["Gone", "Alpha", "Beta"], cards.Select(c => c.Game.Name));   // last played first
        Assert.Equal(day.AddDays(2), cards[1].Reports[0].Start);
        Assert.Equal(2, cards[1].Reports.Count);
        Assert.Empty(cards[2].Reports);
        Assert.False(cards[0].Installed);
        Assert.Equal(3, cards.Sum(c => c.Reports.Count));
    }

    [Fact]
    public void A_hidden_folder_isnt_recorded_unless_a_program_in_it_was_added()
    {
        var catalog = new GameCatalog([], [@"C:\Games"]);
        string[] hidden = [new InstalledGame("Tool", "", @"C:\Games\Tool", null).Key];
        Assert.Equal(GameCatalog.Verdict.NotGame, catalog.Decide(@"C:\Games\Tool\bin\t.exe", [], hidden));
        Assert.Equal(GameCatalog.Verdict.Game, catalog.Decide(@"C:\Games\Tool 2\t.exe", [], hidden));
        Assert.Equal(GameCatalog.Verdict.Game, catalog.Decide(@"C:\Games\Tool\bin\t.exe", [@"C:\Games\Tool\bin\t.exe"], hidden));
    }
}
