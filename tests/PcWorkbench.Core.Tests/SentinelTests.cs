using PcWorkbench.Core.Sentinel;

namespace PcWorkbench.Core.Tests;

public sealed class SentinelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "pcwb-sentinel-" + Guid.NewGuid().ToString("N"));
    private Dictionary<string, List<WatchedItem>?> _now = [];
    private bool _elevated = true;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private SentinelEngine Engine() => new(
        () => _now.Select(kv => new SourceSnapshot(kv.Key, kv.Value)).ToList(), () => _elevated, _dir);

    private static WatchedItem Run(string name, string cmd, bool enabled = true) => new(WatchKind.Startup, "Run|" + name, name, cmd, enabled);

    [Fact]
    public void First_check_only_takes_a_baseline()
    {
        _now[WatchKind.Startup] = [Run("Steam", "steam.exe -silent")];
        var r = Engine().Check();
        Assert.True(r.BaselineCreated);
        Assert.Empty(r.NewChanges);
        Assert.Equal(1, r.WatchedCount);
    }

    [Fact]
    public void Reports_added_removed_changed_and_turned_on()
    {
        var engine = Engine();
        _now[WatchKind.Startup] = [Run("Steam", "steam.exe -silent", enabled: false), Run("Old", "old.exe"), Run("Disc", "discord.exe")];
        engine.Check();

        _now[WatchKind.Startup] = [Run("Steam", "steam.exe -silent", enabled: true), Run("Disc", "C:\\evil\\discord.exe"), Run("New", "new.exe")];
        var changes = engine.Check().NewChanges;

        Assert.Equal(4, changes.Count);
        Assert.Contains(changes, c => c.Name == "Steam" && c.Type == ChangeType.TurnedOn);
        Assert.Contains(changes, c => c.Name == "Old" && c.Type == ChangeType.Removed);
        Assert.Contains(changes, c => c.Name == "New" && c.Type == ChangeType.Added && c.Detail == "new.exe");
        var changed = Assert.Single(changes, c => c.Type == ChangeType.Changed);
        Assert.Equal("discord.exe", changed.OldDetail);
        Assert.Equal("C:\\evil\\discord.exe", changed.Detail);

        // The baseline moved forward: checking again finds nothing new.
        Assert.Empty(engine.Check().NewChanges);
        Assert.Equal(4, engine.Changes.Count);
    }

    [Fact]
    public void Turning_off_is_not_reported()
    {
        var engine = Engine();
        _now[WatchKind.Startup] = [Run("Steam", "steam.exe", enabled: true)];
        engine.Check();
        _now[WatchKind.Startup] = [Run("Steam", "steam.exe", enabled: false)];
        Assert.Empty(engine.Check().NewChanges);
    }

    [Fact]
    public void Unreadable_source_never_reports_everything_removed()
    {
        var engine = Engine();
        _now[WatchKind.Startup] = [Run("Steam", "steam.exe")];
        engine.Check();
        _now[WatchKind.Startup] = null; // e.g. access denied this time
        Assert.Empty(engine.Check().NewChanges);
        _now[WatchKind.Startup] = [Run("Steam", "steam.exe")];
        Assert.Empty(engine.Check().NewChanges); // old items were kept as the baseline
    }

    [Fact]
    public void Changes_made_through_PcWorkbench_are_not_reported()
    {
        var engine = Engine();
        // A name no other test uses: OwnChanges is process-wide.
        _now[WatchKind.Startup] = [Run("OwnToggle", "own.exe", enabled: false)];
        engine.Check();
        OwnChanges.Record(WatchKind.Startup, "Run|OwnToggle");
        _now[WatchKind.Startup] = [Run("OwnToggle", "own.exe", enabled: true)];
        Assert.Empty(engine.Check().NewChanges);
    }

    [Fact]
    public void Switching_admin_rights_refreshes_the_baseline_silently()
    {
        var engine = Engine();
        _elevated = false;
        _now[WatchKind.Task] = [new WatchedItem(WatchKind.Task, @"\A", "A", "a.exe")];
        engine.Check();
        _elevated = true; // as admin, more tasks are visible
        _now[WatchKind.Task] = [new WatchedItem(WatchKind.Task, @"\A", "A", "a.exe"), new WatchedItem(WatchKind.Task, @"\B", "B", "b.exe")];
        var r = engine.Check();
        Assert.Empty(r.NewChanges);
        Assert.NotNull(r.Note);
    }

    [Fact]
    public void Log_survives_restart_and_acknowledge_works()
    {
        var engine = Engine();
        _now[WatchKind.Startup] = [];
        engine.Check();
        _now[WatchKind.Startup] = [Run("New", "new.exe")];
        engine.Check();

        var again = Engine(); // a fresh instance reads the files back
        var change = Assert.Single(again.Changes);
        Assert.Equal(1, again.UnacknowledgedCount);
        again.Acknowledge([change.Id]);
        Assert.Equal(0, Engine().UnacknowledgedCount);
    }

    [Fact]
    public void Log_is_capped()
    {
        var engine = Engine();
        _now[WatchKind.Service] = [];
        engine.Check();
        _now[WatchKind.Service] = Enumerable.Range(0, SentinelEngine.MaxLog + 40)
            .Select(i => new WatchedItem(WatchKind.Service, "svc" + i, "svc" + i, "x.exe")).ToList();
        engine.Check();
        Assert.Equal(SentinelEngine.MaxLog, engine.Changes.Count);
    }

    [Fact]
    public void Hosts_lines_ignore_comments_and_spacing()
    {
        var items = SentinelSources.ParseHosts([
            "# Copyright (c) Microsoft",
            "",
            "127.0.0.1    localhost   # loopback",
            "0.0.0.0\tads.example.com",
        ]).ToList();
        Assert.Equal(["127.0.0.1 localhost", "0.0.0.0 ads.example.com"], items.Select(i => i.Key));
    }

    [Theory]
    [InlineData(WatchKind.Startup, ChangeType.Added, true)]
    [InlineData(WatchKind.Startup, ChangeType.Removed, false)]
    [InlineData(WatchKind.App, ChangeType.Added, false)]
    [InlineData(WatchKind.DefenderExclusion, ChangeType.Added, true)]
    [InlineData(WatchKind.Hosts, ChangeType.Removed, true)]
    [InlineData(WatchKind.Service, ChangeType.Changed, true)]
    public void Notable_changes(string kind, ChangeType type, bool notable)
    {
        var c = new SentinelChange { Id = "1", Time = DateTime.Now, Kind = kind, Key = "k", Type = type, Name = "n" };
        Assert.Equal(notable, c.IsNotable);
    }

    [Fact]
    public void Titles_read_naturally()
    {
        SentinelChange C(string kind, ChangeType t) => new() { Id = "1", Time = DateTime.Now, Kind = kind, Key = "k", Type = t, Name = "n" };
        Assert.Equal("New startup entry", C(WatchKind.Startup, ChangeType.Added).Title);
        Assert.Equal("Scheduled task switched back on", C(WatchKind.Task, ChangeType.TurnedOn).Title);
        Assert.Equal("App installed", C(WatchKind.App, ChangeType.Added).Title);
        Assert.Equal("Service changed", C(WatchKind.Service, ChangeType.Changed).Title);
    }
}
