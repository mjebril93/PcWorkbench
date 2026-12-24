using System.Diagnostics;
using PcWorkbench.Core.Cleaner;

namespace PcWorkbench.Core.Tests;

public sealed class JunkScannerTests : IDisposable
{
    private readonly string _sandbox = Path.Combine(Path.GetTempPath(), "PcWorkbenchTests", Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _outside;
    private static readonly DateTime Now = DateTime.UtcNow;

    public JunkScannerTests()
    {
        _root = Path.Combine(_sandbox, "junk");
        _outside = Path.Combine(_sandbox, "precious");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        // Remove the junction first so cleanup can never recurse into its target.
        foreach (var d in Directory.GetDirectories(_root, "*", SearchOption.AllDirectories))
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d);
        Directory.Delete(_sandbox, recursive: true);
    }

    private static string MakeFile(string path, int bytes, TimeSpan age)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        var t = Now - age;
        File.SetCreationTimeUtc(path, t);
        File.SetLastWriteTimeUtc(path, t);
        return path;
    }

    private JunkCategory Category(TimeSpan minAge, string pattern = "*", bool recursive = true) =>
        new("test", "Test", "", JunkGroup.Windows, [new JunkTarget(_root, pattern, recursive, minAge)]);

    [Fact]
    public async Task Scan_skips_files_newer_than_min_age()
    {
        MakeFile(Path.Combine(_root, "old.tmp"), 100, TimeSpan.FromDays(3));
        MakeFile(Path.Combine(_root, "sub", "old2.tmp"), 50, TimeSpan.FromDays(3));
        MakeFile(Path.Combine(_root, "fresh.tmp"), 1000, TimeSpan.FromMinutes(5));

        var scan = await new JunkScanner(() => Now).ScanAsync(Category(TimeSpan.FromDays(1)));

        Assert.Equal(2, scan.ItemCount);
        Assert.Equal(150, scan.TotalBytes);
        Assert.DoesNotContain(scan.Files, f => f.Path.EndsWith("fresh.tmp"));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(7, 3)]
    [InlineData(30, 2)]
    [InlineData(90, 1)]
    public async Task Chosen_age_decides_what_is_found_and_deleted(int days, int expected)
    {
        foreach (int age in (int[])[0, 3, 10, 45, 120]) MakeFile(Path.Combine(_root, $"{age}.tmp"), 10, TimeSpan.FromDays(age));
        var scanner = new JunkScanner(() => Now);
        var category = (Category(TimeSpan.FromDays(1)) with { UsesAge = true }).OlderThan(TimeSpan.FromDays(days));

        var scan = await scanner.ScanAsync(category);
        var result = await scanner.CleanAsync(scan);

        Assert.Equal(expected, scan.ItemCount);
        Assert.Equal(expected, result.DeletedFiles);
        Assert.Equal(5 - expected, Directory.GetFiles(_root).Length);
    }

    [Fact]
    public void Age_never_lowers_a_minimum_and_skips_caches()
    {
        var update = Category(TimeSpan.FromDays(2)) with { UsesAge = true };
        Assert.Equal(TimeSpan.FromDays(2), update.OlderThan(TimeSpan.FromDays(1)).Targets[0].MinAge);
        Assert.Equal(TimeSpan.FromDays(7), update.OlderThan(TimeSpan.FromDays(7)).Targets[0].MinAge);
        Assert.Equal(TimeSpan.Zero, Category(TimeSpan.Zero).OlderThan(TimeSpan.FromDays(90)).Targets[0].MinAge);
        Assert.All(JunkCatalog.Build().Where(c => c.UsesAge), c => Assert.True(c.Group is JunkGroup.Windows or JunkGroup.System));
        Assert.DoesNotContain(JunkCatalog.Build(), c => c.UsesAge && (c.Kind == JunkKind.RecycleBin || c.Id.Contains("cache") || c.Id.StartsWith("browser-")));
    }

    [Fact]
    public async Task Clean_deletes_scanned_files_removes_empty_folders_and_keeps_root()
    {
        MakeFile(Path.Combine(_root, "a", "b", "old.tmp"), 10, TimeSpan.FromDays(3));
        var fresh = MakeFile(Path.Combine(_root, "keep", "fresh.tmp"), 10, TimeSpan.Zero);
        var scanner = new JunkScanner(() => Now);

        var scan = await scanner.ScanAsync(Category(TimeSpan.FromDays(1)));
        var result = await scanner.CleanAsync(scan);

        Assert.Equal(1, result.DeletedFiles);
        Assert.Equal(10, result.FreedBytes);
        Assert.False(Directory.Exists(Path.Combine(_root, "a")));
        Assert.True(File.Exists(fresh));
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public async Task Never_follows_a_junction_out_of_the_root()
    {
        var precious = MakeFile(Path.Combine(_outside, "important.doc"), 500, TimeSpan.FromDays(30));
        string link = Path.Combine(_root, "link");
        CreateJunction(link, _outside);
        MakeFile(Path.Combine(_root, "old.tmp"), 10, TimeSpan.FromDays(3));
        var scanner = new JunkScanner(() => Now);

        var scan = await scanner.ScanAsync(Category(TimeSpan.Zero));
        var result = await scanner.CleanAsync(scan);

        Assert.Single(scan.Files);
        Assert.Equal(1, result.DeletedFiles);
        Assert.True(File.Exists(precious));
        Assert.True(Directory.Exists(link)); // the junction itself is left alone too
    }

    [Fact]
    public async Task Clean_refuses_a_file_outside_its_target_root()
    {
        var precious = MakeFile(Path.Combine(_outside, "important.doc"), 500, TimeSpan.FromDays(30));
        var category = Category(TimeSpan.Zero);
        var forged = new CategoryScan(category, [new JunkFile(precious, 500, category.Targets[0])], 500, 1);

        var result = await new JunkScanner(() => Now).CleanAsync(forged);

        Assert.Equal(0, result.DeletedFiles);
        Assert.Equal(1, result.SkippedFiles);
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public async Task Pattern_and_non_recursive_targets_only_match_top_level_files()
    {
        MakeFile(Path.Combine(_root, "thumbcache_1.db"), 10, TimeSpan.FromDays(3));
        MakeFile(Path.Combine(_root, "other.db"), 10, TimeSpan.FromDays(3));
        MakeFile(Path.Combine(_root, "sub", "thumbcache_2.db"), 10, TimeSpan.FromDays(3));

        var scan = await new JunkScanner(() => Now).ScanAsync(Category(TimeSpan.Zero, "thumbcache_*.db", recursive: false));

        Assert.Single(scan.Files);
        Assert.EndsWith("thumbcache_1.db", scan.Files[0].Path);
    }

    [Fact]
    public async Task Missing_root_gives_empty_scan()
    {
        var category = new JunkCategory("x", "x", "", JunkGroup.Windows, [new JunkTarget(Path.Combine(_sandbox, "nope"))]);
        var scan = await new JunkScanner(() => Now).ScanAsync(category);
        Assert.Equal(0, scan.ItemCount);
    }

    private static void CreateJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "could not create junction");
    }
}

public class PathGuardTests
{
    [Theory]
    [InlineData(@"C:\Temp\a.txt", @"C:\Temp", true)]
    [InlineData(@"C:\Temp\sub\a.txt", @"C:\Temp\", true)]
    [InlineData(@"C:\Temp", @"C:\Temp", false)]
    [InlineData(@"C:\TempOther\a.txt", @"C:\Temp", false)]
    [InlineData(@"C:\Temp\..\Windows\a.txt", @"C:\Temp", false)]
    [InlineData(@"c:\temp\A.TXT", @"C:\Temp", true)]
    public void IsInside(string path, string root, bool expected) => Assert.Equal(expected, PathGuard.IsInside(path, root));
}
