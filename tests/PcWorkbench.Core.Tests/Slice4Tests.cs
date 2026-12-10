using System.Diagnostics;
using PcWorkbench.Core.Apps;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.DiskUsage;
using PcWorkbench.Core.Drives;

namespace PcWorkbench.Core.Tests;

public class InstalledAppsTests
{
    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Windows\System32\MsiExec.exe",
        @"C:\Program Files\My App\uninstall.exe",
        @"C:\Steam Games\steam.exe",
    };
    private static readonly string[] Dirs = [@"C:\Windows\System32"];

    [Theory]
    [InlineData("MsiExec.exe /X{1234-ABCD}", @"C:\Windows\System32\MsiExec.exe", "/X{1234-ABCD}")]
    [InlineData("\"C:\\Program Files\\My App\\uninstall.exe\" /S", @"C:\Program Files\My App\uninstall.exe", "/S")]
    [InlineData(@"C:\Program Files\My App\uninstall.exe /S --force", @"C:\Program Files\My App\uninstall.exe", "/S --force")]
    [InlineData(@"C:\Steam Games\steam.exe -uninstall", @"C:\Steam Games\steam.exe", "-uninstall")]
    [InlineData(@"C:\Program Files\My App\uninstall.exe", @"C:\Program Files\My App\uninstall.exe", "")]
    public void Splits_uninstall_commands(string command, string file, string args)
    {
        var (f, a) = InstalledAppsService.SplitCommand(command, Files.Contains, Dirs);
        Assert.Equal(file, f, ignoreCase: true);
        Assert.Equal(args, a);
    }

    [Theory]
    [InlineData("20240115", 2024, 1, 15)]
    [InlineData(" 20231231 ", 2023, 12, 31)]
    public void Parses_install_dates(string raw, int y, int m, int d) =>
        Assert.Equal(new DateTime(y, m, d), InstalledAppsService.ParseDate(raw));

    [Theory]
    [InlineData(null)]
    [InlineData("1/15/2024")]
    [InlineData("")]
    public void Rejects_bad_dates(string? raw) => Assert.Null(InstalledAppsService.ParseDate(raw));

    [Fact]
    public void Reads_real_installed_apps()
    {
        var apps = new InstalledAppsService().GetApps();
        Assert.NotEmpty(apps);
        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        Assert.Equal(apps.Count, apps.Select(a => (a.Name.ToUpperInvariant(), a.Version)).Distinct().Count());
    }
}

public sealed class FolderScannerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PcWorkbenchTests", Guid.NewGuid().ToString("N"));
    private readonly string _outside;

    public FolderScannerTests()
    {
        _outside = _root + "_outside";
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        foreach (var d in Directory.GetDirectories(_root, "*", SearchOption.AllDirectories))
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d);
        Directory.Delete(_root, true);
        Directory.Delete(_outside, true);
    }

    private void Make(string rel, int bytes)
    {
        string p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
    }

    [Fact]
    public async Task Sums_sizes_sorts_children_and_finds_largest_files()
    {
        Make("small/a.bin", 100);
        Make("big/b.bin", 5000);
        Make("big/deep/c.bin", 3000);
        Make("top.bin", 10);
        File.WriteAllBytes(Path.Combine(_outside, "huge.bin"), new byte[100_000]);
        var link = Path.Combine(_root, "link");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{_outside}\"") { CreateNoWindow = true, UseShellExecute = false })!)
            p.WaitForExit();
        Assert.True(Directory.Exists(link));

        var result = await new FolderScanner(largestFilesToKeep: 2).ScanAsync(_root);

        Assert.Equal(8110, result.Root.Size);          // junction target not counted
        Assert.Equal(4, result.Root.FileCount);
        Assert.Equal("big", result.Root.Children[0].Name);
        Assert.Equal(8000, result.Root.Children[0].Size);
        Assert.Equal(10, result.Root.OwnFilesSize);
        Assert.Equal([5000L, 3000L], result.LargestFiles.Select(f => f.Size));
    }
}

public class BatteryAndDriveTests
{
    [Theory]
    [InlineData(50000L, 50000L, 0.0)]
    [InlineData(50000L, 40000L, 20.0)]
    [InlineData(50000L, 60000L, 0.0)]   // reports above design clamp to 0% wear
    public void Battery_wear(long design, long full, double expected) =>
        Assert.Equal(expected, BatteryMath.Wear(design, full)!.Value, 3);

    [Fact]
    public void Battery_wear_unknown_without_capacities() => Assert.Null(BatteryMath.Wear(null, 40000));

    [Fact]
    public void Drive_codes_map_to_names()
    {
        Assert.Equal("SSD", DriveHealthService.MediaTypeName(4));
        Assert.Equal("NVMe", DriveHealthService.BusTypeName(17));
        Assert.Equal(DriveHealthState.Warning, DriveHealthService.HealthState(1));
        Assert.Equal(DriveHealthState.Unknown, DriveHealthService.HealthState(null));
    }

    [Fact]
    public void Reads_real_physical_disks()
    {
        var drives = new DriveHealthService().GetDrives();
        Assert.NotEmpty(drives);
        Assert.All(drives, d => Assert.True(d.SizeBytes > 0));
    }
}
