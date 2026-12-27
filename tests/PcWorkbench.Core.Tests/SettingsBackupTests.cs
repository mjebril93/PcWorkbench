using System.IO.Compression;
using PcWorkbench.Core.Backup;
using PcWorkbench.Core.Games;
using PcWorkbench.Core.Settings;

namespace PcWorkbench.Core.Tests;

public sealed class SettingsBackupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0);
    private readonly string _dir = Directory.CreateTempSubdirectory("pcw-backup-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private BackupPlaces Pc(string name) => new(Path.Combine(_dir, name, "roaming"), Path.Combine(_dir, name, "local"), Path.Combine(_dir, name, "mouse"));
    private string FilePath => Path.Combine(_dir, "my" + SettingsBackup.Extension);
    private static void Put(string folder, string name, string text)
    {
        string f = Path.Combine(folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
    }

    private static GameReport Report(string id, int day) => new() { Id = id, Name = id, Path = @"C:\g.exe", Start = Now.AddDays(-day), End = Now.AddDays(-day).AddHours(1) };

    private BackupPlaces OldPc()
    {
        var p = Pc("old");
        new SettingsStore(p.SettingsFolder).Update(s =>
        {
            s.CpuLimitC = 77; s.RemoteEnabled = true; s.AiModel = "x"; s.BootSeen = Now;
            s.GameNames = new() { [@"D:\G\a\"] = "Alpha" }; s.GameFolders = [@"D:\G"];
        });
        new GameReportStore(Path.Combine(p.DataFolder, "games.json")).Add(Report("one", 3));
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(p.DataFolder, "game-pictures")).FullName, "a.png"), [0x89, 0x50, 0x4E, 0x47, 1]);
        Put(p.DataFolder, "remote-devices.json", "secret");
        Put(p.MouseFolder, @"Profiles\Gaming.json", "{\"a\":1}");
        Put(p.MouseFolder, "mappings.json", "{\"m\":1}");
        return p;
    }

    [Fact]
    public void Moves_to_another_pc_and_can_be_undone()
    {
        SettingsBackup.Save(FilePath, OldPc(), "OLD", "1.5.0", Now);
        using (var zip = ZipFile.OpenRead(FilePath)) Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains("remote"));
        var info = SettingsBackup.Read(FilePath);
        Assert.Equal((1, 0, 1, 1, "OLD"), (info.Profiles, info.Macros, info.Reports, info.Pictures, info.PcName));

        var p = Pc("new");
        new SettingsStore(p.SettingsFolder).Update(s => { s.CpuLimitC = 90; s.GameFolders = [@"E:\Mine"]; });
        new GameReportStore(Path.Combine(p.DataFolder, "games.json")).Add(Report("two", 1));
        Put(p.MouseFolder, @"Profiles\Work.json", "{\"w\":1}");
        Put(p.MouseFolder, "mappings.json", "{\"m\":2}");
        string settingsBefore = File.ReadAllText(Path.Combine(p.SettingsFolder, "settings.json"));

        SettingsBackup.LoadAtNextStart(FilePath, p);
        Assert.Equal(90, new SettingsStore(p.SettingsFolder).Current.CpuLimitC);   // nothing changes until the restart
        Assert.True(SettingsBackup.RunPending(p, "NEW", "1.5.0", Now)!.Value.Ok);
        Assert.Null(SettingsBackup.RunPending(p, "NEW", "1.5.0", Now));            // only once

        var s = new SettingsStore(p.SettingsFolder).Current;
        Assert.Equal(77, s.CpuLimitC);
        Assert.False(s.RemoteEnabled);
        Assert.Null(s.AiModel);
        Assert.Null(s.BootSeen);
        Assert.Equal([@"E:\Mine", @"D:\G"], s.GameFolders);
        Assert.Equal("Alpha", s.GameNames[@"D:\G\a\"]);
        Assert.Equal(["two", "one"], new GameReportStore(Path.Combine(p.DataFolder, "games.json")).All.Select(r => r.Id));
        Assert.Equal(["Gaming.json", "Work.json"], Directory.GetFiles(Path.Combine(p.MouseFolder, "Profiles")).Select(Path.GetFileName).Order());

        Assert.True(SettingsBackup.CanUndo(p));
        SettingsBackup.UndoAtNextStart(p);
        Assert.True(SettingsBackup.RunPending(p, "NEW", "1.5.0", Now)!.Value.Ok);
        Assert.Equal(settingsBefore, File.ReadAllText(Path.Combine(p.SettingsFolder, "settings.json")));
        Assert.Equal(["two"], new GameReportStore(Path.Combine(p.DataFolder, "games.json")).All.Select(r => r.Id));
        Assert.Equal("{\"m\":2}", File.ReadAllText(Path.Combine(p.MouseFolder, "mappings.json")));
        Assert.Equal(["Work.json"], Directory.GetFiles(Path.Combine(p.MouseFolder, "Profiles")).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFiles(Path.Combine(p.DataFolder, "game-pictures")));
        Assert.False(SettingsBackup.CanUndo(p));
    }

    private void Zip(params (string Name, string Text)[] entries)
    {
        File.Delete(FilePath);
        using var zip = ZipFile.Open(FilePath, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open());
            w.Write(text);
        }
    }

    private const string Manifest = "{\"Format\":1,\"Created\":\"2026-12-01T00:00:00\"}";

    [Fact]
    public void Refuses_files_that_arent_right()
    {
        File.WriteAllText(FilePath, "hello");
        Assert.Throws<InvalidDataException>(() => SettingsBackup.Read(FilePath));
        Zip(("settings.json", "{}"));
        Assert.Contains("isn't", Assert.Throws<InvalidDataException>(() => SettingsBackup.Read(FilePath)).Message);
        Zip(("manifest.json", "{\"Format\":9}"));
        Assert.Contains("newer", Assert.Throws<InvalidDataException>(() => SettingsBackup.Read(FilePath)).Message);
        Zip(("manifest.json", Manifest), ("settings.json", "{broken"));
        Assert.Throws<InvalidDataException>(() => SettingsBackup.Read(FilePath));
        Zip(("manifest.json", Manifest), ("game-pictures/a.png", "MZ"));
        Assert.Throws<InvalidDataException>(() => SettingsBackup.LoadAtNextStart(FilePath, Pc("new")));
        Assert.False(Directory.Exists(Pc("new").DataFolder));
    }

    [Fact]
    public void Never_writes_outside_its_own_files()
    {
        Zip(("manifest.json", Manifest), ("mouse/Profiles/../../../evil.json", "{}"), ("mouse/Profiles/..\\evil.json", "{}"),
            ("mouse/Profiles/a:b.json", "{}"), ("remote-devices.json", "{}"), ("C:/evil.json", "{}"), ("mouse/Profiles/ok.json", "{}"));
        var p = Pc("new");
        SettingsBackup.Load(FilePath, p, exact: false);
        Assert.Equal(["ok.json"], Directory.GetFiles(Path.Combine(_dir, "new"), "*", SearchOption.AllDirectories).Select(Path.GetFileName));
        Assert.False(File.Exists(Path.Combine(_dir, "evil.json")));
    }

    [Fact]
    public void Odd_values_are_made_safe()
    {
        var s = SettingsBackup.Combine(new AppSettings(), new AppSettings { JunkMinAgeDays = 0, GameNames = null!, GameFolders = null! });
        Assert.Equal(1, s.JunkMinAgeDays);
        Assert.Empty(s.GameNames);
        Assert.Empty(s.GameFolders);
    }
}
