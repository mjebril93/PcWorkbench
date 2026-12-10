using System.Diagnostics;
using Microsoft.Win32;
using PcWorkbench.Core.Shell;
using PcWorkbench.Core.Unlocker;

namespace PcWorkbench.Core.Tests;

public sealed class FileLockFinderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "PcWorkbenchTests", Guid.NewGuid().ToString("N"));
    private readonly FileLockFinder _finder = new();

    public FileLockFinderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var d in Directory.GetDirectories(_dir, "*", SearchOption.AllDirectories))
            if (new DirectoryInfo(d).Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(d);
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void Finds_this_process_holding_a_file()
    {
        string file = Path.Combine(_dir, "locked.txt");
        using (var held = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            var scan = _finder.Find(file);
            var me = Assert.Single(scan.Lockers, l => l.Pid == Environment.ProcessId);
            Assert.Equal(Process.GetCurrentProcess().StartTime.ToUniversalTime().ToFileTimeUtc(), me.CreateTime, tolerance: 10_000_000);
            Assert.False(scan.IsFolder);
        }
        Assert.DoesNotContain(_finder.Find(file).Lockers, l => l.Pid == Environment.ProcessId);
    }

    [Fact]
    public void Checks_files_inside_folders_but_not_through_junctions()
    {
        string folder = Path.Combine(_dir, "folder", "sub");
        Directory.CreateDirectory(folder);
        string inner = Path.Combine(folder, "inner.bin");
        File.WriteAllText(inner, "x");

        string outside = Path.Combine(_dir, "outside");
        Directory.CreateDirectory(outside);
        string outsideFile = Path.Combine(outside, "held.bin");
        using var heldOutside = new FileStream(outsideFile, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        string junction = Path.Combine(_dir, "folder", "link");
        Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{junction}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
        Assert.True(Directory.Exists(junction));

        var root = Path.Combine(_dir, "folder");
        var clean = _finder.Find(root);
        Assert.True(clean.IsFolder);
        Assert.Equal(1, clean.FilesChecked);   // only inner.bin; the junction is skipped
        Assert.DoesNotContain(clean.Lockers, l => l.Pid == Environment.ProcessId);

        using var heldInner = new FileStream(inner, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Contains(_finder.Find(root).Lockers, l => l.Pid == Environment.ProcessId);
    }

    [Fact]
    public void Missing_path_throws_a_clear_error() =>
        Assert.Throws<FileNotFoundException>(() => _finder.Find(Path.Combine(_dir, "nope.txt")));
}

public sealed class ExplorerMenuTests : IDisposable
{
    private const string Root = @"Software\PcWorkbenchTests\Classes";
    private readonly ExplorerMenu _menu = new(Root);

    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\PcWorkbenchTests", false);

    [Fact]
    public void Installs_and_removes_entries()
    {
        Assert.False(_menu.IsInstalled);
        _menu.Install(@"C:\Tools\PcWorkbench.exe");

        Assert.True(_menu.IsInstalled);
        Assert.Equal(@"C:\Tools\PcWorkbench.exe", _menu.InstalledExe);
        using (var cmd = Registry.CurrentUser.OpenSubKey($@"{Root}\Directory\shell\PcWorkbench.DiskUsage\command"))
            Assert.Equal("\"C:\\Tools\\PcWorkbench.exe\" --disk \"%1\"", cmd!.GetValue(null));
        using (var cmd = Registry.CurrentUser.OpenSubKey($@"{Root}\*\shell\PcWorkbench.Unlock\command"))
            Assert.Equal("\"C:\\Tools\\PcWorkbench.exe\" --unlock \"%1\"", cmd!.GetValue(null));

        _menu.Remove();
        Assert.False(_menu.IsInstalled);
        Assert.Null(Registry.CurrentUser.OpenSubKey($@"{Root}\Drive\shell\PcWorkbench.DiskUsage"));
    }
}
