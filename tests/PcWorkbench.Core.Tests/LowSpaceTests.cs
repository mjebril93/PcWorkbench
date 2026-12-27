using PcWorkbench.Core.DiskUsage;
using PcWorkbench.Core.Health;

namespace PcWorkbench.Core.Tests;

public sealed class LowSpaceTests : IDisposable
{
    private const long Gb = 1L << 30;
    private readonly string _dir = Directory.CreateTempSubdirectory("pcw-space-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Tells_once_per_level_and_again_after_it_was_solved()
    {
        const long total = 1000 * Gb;
        Assert.Equal((SpaceLevel.Ok, false), LowSpace.Next(SpaceLevel.Ok, 300 * Gb, total));
        Assert.Equal((SpaceLevel.Low, true), LowSpace.Next(SpaceLevel.Ok, 90 * Gb, total));
        Assert.Equal((SpaceLevel.Low, false), LowSpace.Next(SpaceLevel.Low, 80 * Gb, total));
        Assert.Equal((SpaceLevel.Low, false), LowSpace.Next(SpaceLevel.Low, 105 * Gb, total));      // barely over the limit
        Assert.Equal((SpaceLevel.Critical, true), LowSpace.Next(SpaceLevel.Low, 20 * Gb, total));
        Assert.Equal((SpaceLevel.Critical, false), LowSpace.Next(SpaceLevel.Critical, 70 * Gb, total));
        Assert.Equal((SpaceLevel.Ok, false), LowSpace.Next(SpaceLevel.Critical, 200 * Gb, total));
        Assert.Equal((SpaceLevel.Critical, true), LowSpace.Next(SpaceLevel.Ok, 10 * Gb, total));    // straight to almost full: one notification
    }

    private void Put(string path, int kb, int daysOld = 0)
    {
        string f = Path.Combine(_dir, path);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[kb * 1024]);
        if (daysOld > 0) File.SetCreationTimeUtc(f, DateTime.UtcNow.AddDays(-daysOld));
    }

    [Fact]
    public async Task Names_the_folders_that_got_new_files()
    {
        Put(@"Steam\steamapps\common\Racer\data\a.pak", 400);
        Put(@"Steam\steamapps\common\Racer\data2\b.pak", 200);
        Put(@"Steam\steamapps\common\Old game\c.pak", 900, daysOld: 100);
        Put(@"Users\me\Downloads\x.iso", 120);
        Put(@"Users\me\Downloads\y.iso", 130);
        Put(@"Users\me\Documents\note.txt", 2);
        Put(@"Windows\WinSxS\w.dll", 150);
        var root = (await new FolderScanner().ScanAsync(_dir)).Root;
        Assert.Equal((400 + 200 + 120 + 130 + 2 + 150) * 1024, root.AddedSize);
        var found = RecentGrowth.Find(root, atLeast: 100 * 1024);
        Assert.Equal(["Racer", "Downloads", "Windows"], found.Select(f => f.Name));
        Assert.Equal(600 * 1024, found[0].Added);
        Assert.Empty(RecentGrowth.Find(root));   // far below the real limit
    }
}
