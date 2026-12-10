using PcWorkbench.Core.AppUpdates;

namespace PcWorkbench.Core.Tests;

public sealed class AppUpdaterTests
{
    // Real output captured from this PC (trimmed), including the spinner winget draws before the table.
    private const string Sample =
        "   - \r   \\ \r   | \r" +
        "Name                                                         Id                                     Version         Available       Source\n" +
        "------------------------------------------------------------------------------------------------------------------------------------------\n" +
        "ChatGPT                                                      OpenAI.ChatGPT                         26.1123.13983.0 26.1201.5006.0  winget\n" +
        "Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37025 Microsoft.VCRedist.2015+.x64           14.52.37025.0   14.52.37029.0   winget\n" +
        "Unity Hub 3.21.2                                             Unity.UnityHub                         3.21.2.65535    4.0.3.65535     winget\n" +
        "3 upgrades available.\n";

    [Fact]
    public void Parses_rows_by_header_columns()
    {
        var list = WingetOutput.ParseTable(Sample);
        Assert.Equal(3, list.Count);
        Assert.Equal(new AppUpgrade("ChatGPT", "OpenAI.ChatGPT", "26.1123.13983.0", "26.1201.5006.0", "winget"), list[0]);
        Assert.Equal("Microsoft Visual C++ v14 Redistributable (x64) - 14.52.37025", list[1].Name);
        Assert.Equal("Microsoft.VCRedist.2015+.x64", list[1].Id);
        Assert.Equal("4.0.3.65535", list[2].Available);
    }

    [Fact]
    public void Narrow_columns_still_parse()
    {
        const string narrow =
            "Name        Id             Version Available Source\r\n" +
            "---------------------------------------------------\r\n" +
            "VLC media … VideoLAN.VLC   3.0.21  3.0.24    winget\r\n" +
            "\r\n" +
            "1 upgrades available.\r\n";
        var list = WingetOutput.ParseTable(narrow);
        var vlc = Assert.Single(list);
        Assert.Equal("VideoLAN.VLC", vlc.Id);
        Assert.Equal("3.0.24", vlc.Available);
    }

    [Fact]
    public void Truncated_ids_are_skipped_never_passed_to_winget()
    {
        const string truncated =
            "Name    Id            Version Available Source\n" +
            "----------------------------------------------\n" +
            "Thing   Some.VeryLong… 1.0     2.0       winget\n";
        Assert.Empty(WingetOutput.ParseTable(truncated));
    }

    [Theory]
    [InlineData("No installed package found matching input criteria.")]
    [InlineData("")]
    [InlineData("Failed when searching source: winget\nAn unexpected error occurred")]
    public void No_table_means_no_rows(string output) => Assert.Empty(WingetOutput.ParseTable(output));

    [Theory]
    [InlineData("OpenAI.ChatGPT", true)]
    [InlineData("Microsoft.VCRedist.2015+.x64", true)]
    [InlineData("9NBLGGH4NNS1", true)]
    [InlineData("Foo.Bar --override evil", false)]
    [InlineData("Foo\"Bar", false)]
    [InlineData("Foo.Ba…", false)]
    public void Only_plain_ids_are_safe(string id, bool safe) => Assert.Equal(safe, WingetOutput.IsSafeId(id));

    private static readonly AppUpgrade Vlc = new("VLC", "VideoLAN.VLC", "3.0.21", "3.0.24", "winget");

    [Fact]
    public void Exit_codes_map_to_outcomes()
    {
        Assert.Equal(UpgradeStatus.Updated, WingetOutput.Outcome(Vlc, 0, "Successfully installed").Status);
        var running = WingetOutput.Outcome(Vlc, unchecked((int)0x8A150101), "");
        Assert.Equal(UpgradeStatus.Failed, running.Status);
        Assert.Contains("running", running.Message);
        Assert.Equal(UpgradeStatus.NeedsRestart, WingetOutput.Outcome(Vlc, unchecked((int)0x8A150109), "").Status);
    }

    [Fact]
    public void Unknown_failure_reports_winget_last_line()
    {
        var o = WingetOutput.Outcome(Vlc, 1603, "Found VLC [VideoLAN.VLC]\nStarting package install...\nInstaller failed with exit code: 1603\n");
        Assert.Equal(UpgradeStatus.Failed, o.Status);
        Assert.Equal("Installer failed with exit code: 1603", o.Message);
    }

    [Theory]
    [InlineData("  ██████████▒▒▒▒▒▒  34.0 MB / 120 MB", "Downloading 34.0 MB / 120 MB")]
    [InlineData("Starting package install...", "Installing…")]
    [InlineData("   - ", null)]
    [InlineData("Found VLC media player [VideoLAN.VLC] Version 3.0.24", null)]
    public void Progress_lines(string line, string? expected) => Assert.Equal(expected, WingetOutput.ProgressText(line));
}
