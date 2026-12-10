using PcWorkbench.Core.Repair;

namespace PcWorkbench.Core.Tests;

public sealed class RepairTests
{
    private static (List<string> Lines, List<string> Progress) Split(params string[] chunks)
    {
        var lines = new List<string>();
        var progress = new List<string>();
        var s = new OutputSplitter(lines.Add, progress.Add);
        foreach (var c in chunks) s.Feed(c);
        s.Flush();
        return (lines, progress);
    }

    [Fact]
    public void Splitter_turns_carriage_return_redraws_into_progress()
    {
        var (lines, progress) = Split("Beginning verification.\r\n", "Verification 10% complete.\rVerification 55% complete.\r", "Verification 100% complete.\r\n", "Done\r\n");
        Assert.Equal(["Beginning verification.", "Verification 100% complete.", "Done"], lines);
        Assert.Equal(["Verification 10% complete.", "Verification 55% complete."], progress);
    }

    [Fact]
    public void Splitter_handles_crlf_split_across_chunks_and_nul_chars()
    {
        var (lines, _) = Split("one\r", "\ntw\0o\r\n", "three");
        Assert.Equal(["one", "two", "three"], lines);
    }

    [Fact]
    public void Splitter_treats_sfc_double_carriage_return_as_one_line_end()
    {
        var (lines, progress) = Split("You must be an administrator running a console session in order to\r\r\nuse the sfc utility.\r\r\n");
        Assert.Equal(["You must be an administrator running a console session in order to", "use the sfc utility."], lines);
        Assert.Empty(progress);
    }

    [Fact]
    public void Splitter_skips_blank_lines() =>
        Assert.Equal(["a", "b"], Split("a\r\n\r\n   \r\nb\n").Lines);

    private static RepairRun Run(string output, params int[] codes) => new(output, codes.Length == 0 ? [0] : codes);

    [Theory]
    [InlineData("Windows Resource Protection did not find any integrity violations.", RepairSeverity.Ok)]
    [InlineData("Windows Resource Protection found corrupt files and successfully repaired them.", RepairSeverity.Fixed)]
    [InlineData("Windows Resource Protection found corrupt files but was unable to fix some of them.", RepairSeverity.Warning)]
    [InlineData("Windows Resource Protection could not perform the requested operation.", RepairSeverity.Error)]
    public void Sfc_results(string output, RepairSeverity expected) => Assert.Equal(expected, Interpret.Sfc(Run(output)).Severity);

    [Fact]
    public void Dism_success_and_missing_source()
    {
        Assert.Equal(RepairSeverity.Fixed, Interpret.Dism(Run("The restore operation completed successfully.\nThe operation completed successfully.")).Severity);
        var bad = Interpret.Dism(Run("Error: 0x800f081f\nThe source files could not be found.", unchecked((int)0x800f081f)));
        Assert.Equal(RepairSeverity.Error, bad.Severity);
        Assert.Contains("download", bad.Title, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0, RepairSeverity.Ok)]
    [InlineData(1, RepairSeverity.Fixed)]
    [InlineData(3, RepairSeverity.Warning)]
    public void Chkdsk_exit_codes(int code, RepairSeverity expected) => Assert.Equal(expected, Interpret.Chkdsk(Run("", code)).Severity);

    [Fact]
    public void Trim_on_a_hard_drive_is_a_warning_not_an_error() =>
        Assert.Equal(RepairSeverity.Warning, Interpret.Trim(Run("Optimize-Volume : The operation requested is not supported by the hardware backing the volume.", 1)).Severity);

    [Fact]
    public void Network_reset_needs_every_step()
    {
        Assert.Equal(RepairSeverity.Fixed, Interpret.NetReset(Run("Successfully reset the Winsock Catalog.", 0, 0)).Severity);
        Assert.Equal(RepairSeverity.Warning, Interpret.NetReset(Run("Access is denied.", 1, 1)).Severity);
    }

    [Fact]
    public void Catalog_is_well_formed_and_programs_exist()
    {
        var all = RepairCatalog.All;
        Assert.Equal(all.Count, all.Select(t => t.Id).Distinct().Count());
        foreach (var step in all.SelectMany(t => t.Steps).OfType<CommandStep>())
        {
            Assert.True(Path.IsPathRooted(step.Exe), step.Exe);
            if (!step.Exe.EndsWith("wsreset.exe", StringComparison.OrdinalIgnoreCase)) // not on every edition (e.g. Server)
                Assert.True(File.Exists(step.Exe), step.Exe);
        }
        Assert.True(all.Single(t => t.Id == "battery").LaptopOnly);
        Assert.True(all.Where(t => t.Id is "sfc" or "dism" or "chkdsk" or "netreset" or "wureset" or "audio" or "trim").All(t => t.NeedsAdmin));
    }

    [Fact]
    public async Task Runner_captures_output_and_exit_code_of_a_real_command()
    {
        var tool = new RepairTool("t", "T", "", "", "", false,
            [new CommandStep("echo", Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c echo hello& exit /b 3")],
            r => new RepairOutcome(r.Has("hello") && r.LastExit == 3 ? RepairSeverity.Ok : RepairSeverity.Error, "", ""));
        var lines = new List<string>();
        var outcome = await RepairRunner.RunAsync(tool, lines.Add, _ => { }, CancellationToken.None);
        Assert.Equal(RepairSeverity.Ok, outcome.Severity);
        Assert.Contains("hello", lines);
    }

    [Fact]
    public async Task Runner_stops_a_long_command_when_cancelled()
    {
        var tool = new RepairTool("t", "T", "", "", "", false,
            [new CommandStep("wait", Path.Combine(Environment.SystemDirectory, "ping.exe"), "127.0.0.1 -n 30")],
            _ => new RepairOutcome(RepairSeverity.Ok, "", ""));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var outcome = await RepairRunner.RunAsync(tool, _ => { }, _ => { }, cts.Token);
        Assert.Equal(RepairSeverity.Cancelled, outcome.Severity);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Clearing_a_folder_removes_contents_but_not_links_targets()
    {
        string root = Path.Combine(Path.GetTempPath(), "pcwb-repair-" + Guid.NewGuid().ToString("N"));
        string cache = Path.Combine(root, "Download");
        string outside = Path.Combine(root, "Important");
        Directory.CreateDirectory(Path.Combine(cache, "sub"));
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(cache, "a.cab"), "x");
        File.WriteAllText(Path.Combine(cache, "sub", "b.cab"), "y");
        File.WriteAllText(Path.Combine(outside, "keep.txt"), "keep");
        string link = Path.Combine(cache, "link");
        bool linked = true;
        try { Directory.CreateSymbolicLink(link, outside); } catch (IOException) { linked = false; } catch (UnauthorizedAccessException) { linked = false; }

        int code = await RepairFiles.ClearFolderAsync(cache, _ => { }, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.True(Directory.Exists(cache));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cache));
        Assert.True(File.Exists(Path.Combine(outside, "keep.txt")));
        if (linked) Assert.True(Directory.Exists(outside)); // the link was removed, not what it pointed to
        Directory.Delete(root, true);
    }
}
