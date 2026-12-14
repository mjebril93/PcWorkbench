using PcWorkbench.Core.Ask;
using PcWorkbench.Core.Boot;
using PcWorkbench.Core.Remote;
using PcWorkbench.Core.Sentinel;

namespace PcWorkbench.Core.Tests;

/// <summary>Ask your PC's facts about Sentinel, the phone remote and start-up time, from made-up records.</summary>
public class AskSentinelRemoteTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 18, 0, 0);
    private static readonly AskPeriod Week = new(Now.Date.AddDays(-6), Now, "the last 7 days");
    private static int _n;

    private static SentinelEntry E(string kind, string name, DateTime time) => new(
        new SentinelChange { Id = (++_n).ToString(), Time = time, Kind = kind, Key = name, Type = ChangeType.Added, Name = name, Detail = "x" }, [], false);

    private static Explanation Why(SentinelEntry e) => e.Change.Name switch
    {
        "ActionCenterTask" => new("Windows notifications: daily clean-up", "Built into Windows", Verdict.Routine, "Windows does this regularly.", null),
        "Updater" => new("Updater", "Unknown publisher", Verdict.WorthALook, "It runs from your user folder and names no publisher.", null),
        "hosts" => new("example.com → 1.2.3.4", null, Verdict.Check, "Something changed where a website points.", null),
        _ => new(e.Change.Name, "Valve Corporation", Verdict.Normal, "Valve Corporation installed it with its app.", null),
    };

    [Fact]
    public void Changes_list_the_notable_ones_worst_first_and_only_count_housekeeping()
    {
        var entries = new[]
        {
            E(WatchKind.Task, "ActionCenterTask", Now.AddDays(-1)),
            E(WatchKind.Startup, "Steam", Now.AddDays(-2)),
            E(WatchKind.Startup, "Updater", Now.AddDays(-3)),
            E(WatchKind.Hosts, "hosts", Now.AddDays(-4)),
            E(WatchKind.Startup, "Old", Now.AddDays(-20)),   // outside the week
        };
        var facts = AskFacts.Changes(entries, Week, Why, e => e.Change.Name).ToList();

        Assert.Contains("3 changes", facts[0]);
        Assert.Contains("1 marked Check this, 1 Worth a look, 1 Normal", facts[0]);
        Assert.Contains("1 routine Windows housekeeping change", facts[0]);
        Assert.Contains("example.com", facts[1]);          // Check this comes first
        Assert.Contains("Updater", facts[2]);
        Assert.Contains("Steam", facts[3]);
        Assert.DoesNotContain(facts, f => f.Contains("Old") || f.Contains("notifications"));
    }

    [Fact]
    public void No_changes_says_so_plainly()
    {
        var facts = AskFacts.Changes([E(WatchKind.Task, "ActionCenterTask", Now.AddHours(-2))], Week, Why, e => e.Change.Name).ToList();
        var only = Assert.Single(facts);
        Assert.StartsWith("Sentinel noticed no changes", only);
        Assert.Contains("1 routine Windows housekeeping change too", only);
    }

    [Fact]
    public void Remote_lists_paired_phones_and_when_they_were_used()
    {
        var phones = new[]
        {
            new PairedDevice("1", "Pixel 9", "h", new DateTime(2026, 12, 1), Now.AddHours(-3)),
            new PairedDevice("2", "iPad", "h", new DateTime(2026, 12, 5), null),
        };
        var facts = AskFacts.Remote(true, true, phones, publicNetwork: false, Now).ToList();
        Assert.Contains("is on", facts[0]);
        Assert.Contains("2 paired phones", facts[1]);
        Assert.Contains("Pixel 9 (paired 1 Dec 2026, last used today at 15:00)", facts[1]);
        Assert.Contains("iPad (paired 5 Dec 2026, never used since)", facts[1]);
        Assert.DoesNotContain(facts, f => f.Contains("Public"));
    }

    [Fact]
    public void Remote_off_with_no_phones_and_a_public_network_warning()
    {
        Assert.Equal(["The phone remote is switched off (Phone remote page).", "No phones are paired, so no phone can use the remote."],
            AskFacts.Remote(false, false, [], publicNetwork: false, Now));
        Assert.Contains(AskFacts.Remote(true, true, [], publicNetwork: true, Now), f => f.Contains("Public"));
    }

    [Fact]
    public void Boot_needs_admin_and_otherwise_names_the_culprit()
    {
        Assert.Contains("administrator", Assert.Single(AskFacts.Boot(BootHistory.Empty, canRead: false, Now)));

        var boots = Enumerable.Range(1, 6).Select(i => new BootRecord(Now.AddDays(-i), 25_000, 15_000, false, 8))
            .Prepend(new BootRecord(Now.AddHours(-2), 58_000, 31_000, false, 8)).ToList();
        var slow = new[] { new BootSlowdown(Now.AddHours(-2), Now.AddHours(-2), SlowdownKind.App, "ArmouryCrate.exe", "Armoury Crate", 9000, 6400) };
        var facts = AskFacts.Boot(new BootHistory(boots, slow), canRead: true, Now).ToList();
        Assert.Contains("58 s", facts[0]);
        Assert.Contains(facts, f => f.Contains("Armoury Crate") && f.Contains("slowed 1 start"));
    }
}
