using PcWorkbench.Core.Sentinel;

namespace PcWorkbench.Core.Tests;

/// <summary>Sentinel's plain-words explanations, with a made-up PC (no real files are read).</summary>
public class SentinelExplainerTests
{
    private static readonly DateTime T = new(2026, 12, 14, 14, 47, 0);

    private static readonly Dictionary<string, string?> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        [@"C:\Program Files (x86)\Steam\steam.exe"] = "Valve Corporation",
        [@"C:\Program Files\Microsoft OneDrive\OneDriveStandaloneUpdater.exe"] = "Microsoft Corporation",
        [@"C:\Windows\System32\rundll32.exe"] = "Microsoft Corporation",
        [@"C:\Users\Sam\AppData\Local\Discord\Update.exe"] = "Discord Inc.",
        [@"C:\Users\Sam\AppData\Local\Temp\x1\run.exe"] = null,
        [@"C:\Program Files\Tool\tool.exe"] = null,
    };

    private static readonly ExplainContext Ctx = new(@"C:\Windows", [@"C:\Program Files", @"C:\Program Files (x86)", @"C:\ProgramData"],
        @"C:\Users\Sam", Files.ContainsKey, p => Files.GetValueOrDefault(p));

    private static int _n;

    private static SentinelChange C(string kind, ChangeType type, string name, string? detail, string? key = null, DateTime? time = null) => new()
    {
        Id = (++_n).ToString(), Time = time ?? T, Kind = kind, Key = key ?? name, Type = type, Name = name, Detail = detail,
    };

    [Theory]
    [InlineData("ActionCenterDeferralTask-{bd48966b-c4ef-4821-9acd-4308965ebe8b}", "ActionCenterDeferralTask")]
    [InlineData("ActionCenterTriggerTask-128000000001627409-render-{2ea2a923-8568-4a59-89e2-22e413bbc351}", "ActionCenterTriggerTask-render")]
    [InlineData("OneDrive Reporting Task-S-1-5-21-3193315197-1155195970-2074917303-1002", "OneDrive Reporting Task")]
    [InlineData("NVIDIA App SelfUpdate_{B2FE1952-0186-46C3-BAEC-A80AA35AC5B8}", "NVIDIA App SelfUpdate")]
    [InlineData("Steam", "Steam")]
    public void Names_lose_random_ids(string raw, string clean) => Assert.Equal(clean, SentinelExplainer.CleanName(raw));

    [Fact]
    public void Windows_notification_tasks_are_routine_with_a_plain_name()
    {
        var x = SentinelExplainer.Explain(C(WatchKind.Task, ChangeType.Added, "ActionCenterDeferralTask-{bd48966b-c4ef-4821-9acd-4308965ebe8b}",
            "ComHandler", key: @"\SoftLanding\S-1-5-21-1-2-3-1002\ActionCenterDeferralTask-{bd48966b-c4ef-4821-9acd-4308965ebe8b}"), Ctx);
        Assert.Equal(Verdict.Routine, x.Verdict);
        Assert.Equal("Windows notifications: held-back notification", x.Name);
        Assert.Equal("Built into Windows", x.Source);
    }

    [Fact]
    public void Program_files_app_is_normal_and_names_the_publisher()
    {
        var x = SentinelExplainer.Explain(C(WatchKind.Startup, ChangeType.Added, "Steam", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent"), Ctx);
        Assert.Equal(Verdict.Normal, x.Verdict);
        Assert.Equal(@"Valve Corporation · C:\Program Files (x86)\Steam\steam.exe", x.Source);
        Assert.Contains("Valve Corporation installed it", x.VerdictText);
    }

    [Fact]
    public void Microsoft_updaters_and_windows_programs_are_routine()
    {
        Assert.Equal(Verdict.Routine, SentinelExplainer.Explain(C(WatchKind.Task, ChangeType.Added, "OneDrive Reporting Task-S-1-5-21-1-2-3-1002",
            @"C:\Program Files\Microsoft OneDrive\OneDriveStandaloneUpdater.exe /reporting", key: @"\OneDrive Reporting Task"), Ctx).Verdict);
        Assert.Equal(Verdict.Routine, SentinelExplainer.Explain(C(WatchKind.Startup, ChangeType.Added, "X",
            @"C:\Windows\System32\rundll32.exe shell32.dll,Foo"), Ctx).Verdict);
    }

    [Fact]
    public void User_folder_app_is_normal_and_hides_the_profile_path()
    {
        var x = SentinelExplainer.Explain(C(WatchKind.Startup, ChangeType.Added, "Discord", @"C:\Users\Sam\AppData\Local\Discord\Update.exe --processStart Discord.exe"), Ctx);
        Assert.Equal(Verdict.Normal, x.Verdict);
        Assert.Equal(@"Discord Inc. · Your user folder\AppData\Local\Discord\Update.exe", x.Source);
    }

    [Fact]
    public void Temp_folder_no_publisher_missing_program_are_worth_a_look()
    {
        Assert.Equal(Verdict.WorthALook, SentinelExplainer.Explain(C(WatchKind.Task, ChangeType.Added, "Updater", @"C:\Users\Sam\AppData\Local\Temp\x1\run.exe"), Ctx).Verdict);
        Assert.Equal(Verdict.WorthALook, SentinelExplainer.Explain(C(WatchKind.Startup, ChangeType.Added, "Tool", @"C:\Program Files\Tool\tool.exe"), Ctx).Verdict);
        var gone = SentinelExplainer.Explain(C(WatchKind.Startup, ChangeType.Added, "Old", "\"C:\\Program Files\\Gone\\gone.exe\" /bg"), Ctx);
        Assert.Equal(Verdict.WorthALook, gone.Verdict);
        Assert.Equal(@"Program not found: C:\Program Files\Gone\gone.exe", gone.Source);
    }

    [Fact]
    public void Removed_or_emptied_entries_need_nothing()
    {
        var removed = SentinelExplainer.Explain(C(WatchKind.Service, ChangeType.Removed, "Fan", @"C:\Program Files (x86)\Gone\fan.exe"), Ctx);
        Assert.Equal((Verdict.Normal, @"Ran C:\Program Files (x86)\Gone\fan.exe"), (removed.Verdict, removed.Source));
        var emptied = SentinelExplainer.Explain(C(WatchKind.Service, ChangeType.Changed, "Cert", ""), Ctx);
        Assert.Equal(Verdict.Normal, emptied.Verdict);
        Assert.Contains("uninstalling", emptied.VerdictText);
    }

    [Fact]
    public void Security_changes_say_check_this()
    {
        Assert.Equal(Verdict.Check, SentinelExplainer.Explain(C(WatchKind.Service, ChangeType.Added, "Helper", @"C:\Users\Sam\AppData\Local\Temp\x1\run.exe"), Ctx).Verdict);
        Assert.Equal(Verdict.Check, SentinelExplainer.Explain(C(WatchKind.Hosts, ChangeType.Added, "0.0.0.0 example.com", ""), Ctx).Verdict);
        Assert.Equal(Verdict.Check, SentinelExplainer.Explain(C(WatchKind.DefenderExclusion, ChangeType.Added, @"Folder: C:\x", ""), Ctx).Verdict);
        Assert.Equal(Verdict.Normal, SentinelExplainer.Explain(C(WatchKind.Hosts, ChangeType.Removed, "0.0.0.0 example.com", ""), Ctx).Verdict);
    }

    [Fact]
    public void Removed_and_readded_with_a_new_id_becomes_one_renewed_row()
    {
        var removed = C(WatchKind.Task, ChangeType.Removed, "ActionCenterRefreshForExpirationTask-{af28eeb6-cb67-4a35-b5b3-ddacc077f722}", "ComHandler");
        var added = C(WatchKind.Task, ChangeType.Added, "ActionCenterRefreshForExpirationTask-{93c3cd56-0673-40ce-b980-7035ce8341c4}", "ComHandler");
        var other = C(WatchKind.Task, ChangeType.Added, "Something else", "x.exe");
        var rows = SentinelExplainer.Group([removed, added, other]);
        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].Renewed);
        Assert.Same(added, rows[0].Change);
        Assert.Equal(2, rows[0].Ids.Count());
        Assert.False(rows[1].Renewed);
    }

    [Fact]
    public void Same_name_in_different_checks_is_not_merged()
    {
        var rows = SentinelExplainer.Group([
            C(WatchKind.Task, ChangeType.Removed, "Task-{af28eeb6-cb67-4a35-b5b3-ddacc077f722}", "a.exe", time: T),
            C(WatchKind.Task, ChangeType.Added, "Task-{93c3cd56-0673-40ce-b980-7035ce8341c4}", "a.exe", time: T.AddHours(-3))]);
        Assert.Equal(2, rows.Count);
    }

    [Fact]
    public void Renewed_normal_entry_counts_as_routine()
    {
        var rows = SentinelExplainer.Group([
            C(WatchKind.Task, ChangeType.Removed, "Steam update-{af28eeb6-cb67-4a35-b5b3-ddacc077f722}", "\"C:\\Program Files (x86)\\Steam\\steam.exe\""),
            C(WatchKind.Task, ChangeType.Added, "Steam update-{93c3cd56-0673-40ce-b980-7035ce8341c4}", "\"C:\\Program Files (x86)\\Steam\\steam.exe\"")]);
        var x = SentinelExplainer.Explain(rows.Single(), Ctx);
        Assert.Equal(Verdict.Routine, x.Verdict);
        Assert.Contains("only its ID changed", x.VerdictText);
    }
}
