using Microsoft.Win32;
using PcWorkbench.Core.RegistryCleaner;

namespace PcWorkbench.Core.Tests;

public sealed class RegistryCleanerTests : IDisposable
{
    private const string Base = @"Software\PcWorkbenchTests\RegCleaner";
    private const string U = Base + @"\User\";
    private const string M = Base + @"\Machine\";
    private static readonly string Notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
    private const string Gone = @"C:\PcWorkbenchDefinitelyMissing\app.exe";

    private readonly RegistryLocations _loc = new(Registry.CurrentUser, U, Registry.CurrentUser, M);
    private readonly string _backups = Path.Combine(Path.GetTempPath(), "PcWorkbenchTests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Base, false);
        if (Directory.Exists(_backups)) Directory.Delete(_backups, true);
    }

    private static RegistryKey Key(string path) => Registry.CurrentUser.CreateSubKey(path);

    private void Uninstall(string name, string uninstall, string? location = null, int? msi = null)
    {
        using var k = Key(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + name);
        k.SetValue("DisplayName", name);
        k.SetValue("UninstallString", uninstall);
        if (location is not null) k.SetValue("InstallLocation", location);
        if (msi is not null) k.SetValue("WindowsInstaller", msi.Value, RegistryValueKind.DWord);
    }

    private void Seed()
    {
        Uninstall("Gone App", $"\"{Gone}\" /uninstall");
        Uninstall("Unquoted Gone", @"C:\PcWorkbench Missing Dir\unins000.exe /SILENT");
        Uninstall("Present App", $"\"{Notepad}\"");
        Uninstall("Folder Still There", $"\"{Gone}\"", location: Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Uninstall("Msi App", $"\"{Gone}\"", msi: 1);
        Uninstall("Msiexec App", "MsiExec.exe /X{12345678-1234-1234-1234-123456789012}");

        using (var k = Key(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\gone.exe")) k.SetValue(null, Gone);
        using (var k = Key(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\notepad.exe")) k.SetValue(null, Notepad);

        using (var k = Key(U + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"))
        {
            k.SetValue("GoneTray", $"\"{Gone}\" --tray");
            k.SetValue("Notepad", $"\"{Notepad}\"");
            k.SetValue("Rundll", "rundll32.exe shell32.dll,Control_RunDLL");
            k.SetValue("Network", @"\\server\share\tool.exe");
        }
        using (var k = Key(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedDLLs"))
        {
            k.SetValue(@"C:\PcWorkbenchDefinitelyMissing\old.dll", 1, RegistryValueKind.DWord);
            k.SetValue(Notepad, 1, RegistryValueKind.DWord);
        }
        using (var k = Key(U + @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache"))
        {
            k.SetValue(Gone + ".FriendlyAppName", "Gone App");
            k.SetValue(Notepad + ".FriendlyAppName", "Notepad");
        }
        using (var k = Key(U + @"Software\Classes\Applications\gone.exe\shell\open\command")) k.SetValue(null, $"\"{Gone}\" \"%1\"");
    }

    [Fact]
    public void Flags_only_clearly_broken_entries()
    {
        Seed();
        var issues = new RegistryScanner(_loc).Scan();

        Assert.Equal(["Gone App", "Unquoted Gone"], issues.Where(i => i.Category == IssueCategory.UninstallLeftovers).Select(i => i.Title).Order());
        Assert.Equal("gone.exe", Assert.Single(issues, i => i.Category == IssueCategory.AppPaths).Title);
        Assert.Equal("GoneTray", Assert.Single(issues, i => i.Category == IssueCategory.StartupEntries).ValueName);
        Assert.Equal("old.dll", Assert.Single(issues, i => i.Category == IssueCategory.SharedDlls).Title);
        Assert.Equal(Gone + ".FriendlyAppName", Assert.Single(issues, i => i.Category == IssueCategory.MuiCache).ValueName);
        Assert.Equal("gone.exe", Assert.Single(issues, i => i.Category == IssueCategory.OpenWithApps).Title);
        Assert.Equal(7, issues.Count);
    }

    [Fact]
    public void Fix_backs_up_removes_and_undo_restores_exactly()
    {
        Seed();
        // Extra value kinds and a sub-key on an entry that will be removed whole.
        using (var k = Key(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Gone App"))
        {
            k.SetValue("Expand", @"%SystemRoot%\x", RegistryValueKind.ExpandString);
            k.SetValue("Multi", new[] { "a", "b c" }, RegistryValueKind.MultiString);
            k.SetValue("Dword", unchecked((int)0xFFFFFFF0), RegistryValueKind.DWord);
            k.SetValue("Qword", 1234567890123L, RegistryValueKind.QWord);
            k.SetValue("Bin", new byte[] { 0, 1, 254 }, RegistryValueKind.Binary);
            using var sub = k.CreateSubKey(@"Nested\Deeper");
            sub.SetValue("x", "y");
        }

        var fixer = new RegistryFixer(_loc, _backups);
        var issues = new RegistryScanner(_loc).Scan();
        var result = fixer.Fix(issues);

        Assert.Equal(7, result.Fixed);
        Assert.Empty(result.Errors);
        Assert.Empty(new RegistryScanner(_loc).Scan());
        Assert.Null(Registry.CurrentUser.OpenSubKey(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Gone App"));
        using (var run = Registry.CurrentUser.OpenSubKey(U + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"))
        {
            Assert.Null(run!.GetValue("GoneTray"));
            Assert.NotNull(run.GetValue("Notepad")); // untouched neighbours
        }
        Assert.NotNull(Registry.CurrentUser.OpenSubKey(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Present App"));

        string reg = File.ReadAllText(result.RegFilePath);
        Assert.StartsWith("Windows Registry Editor Version 5.00", reg);
        Assert.Contains("\"Dword\"=dword:fffffff0", reg);
        Assert.Contains(@"\Gone App\Nested\Deeper]", reg);
        Assert.Single(fixer.ListBackups());

        var (restored, errors) = fixer.Undo(result.BackupPath);
        Assert.Equal(7, restored);
        Assert.Empty(errors);
        Assert.Equal(7, new RegistryScanner(_loc).Scan().Count);
        Assert.Empty(fixer.ListBackups()); // marked as restored

        using var back = Registry.CurrentUser.OpenSubKey(M + @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Gone App")!;
        Assert.Equal(@"%SystemRoot%\x", back.GetValue("Expand", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        Assert.Equal(RegistryValueKind.ExpandString, back.GetValueKind("Expand"));
        Assert.Equal(new[] { "a", "b c" }, back.GetValue("Multi"));
        Assert.Equal(unchecked((int)0xFFFFFFF0), back.GetValue("Dword"));
        Assert.Equal(1234567890123L, back.GetValue("Qword"));
        Assert.Equal(new byte[] { 0, 1, 254 }, back.GetValue("Bin"));
        using var deeper = back.OpenSubKey(@"Nested\Deeper")!;
        Assert.Equal("y", deeper.GetValue("x"));
    }

    [Theory]
    [InlineData(@"relative\app.exe")]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData("")]
    public void Uncertain_paths_are_never_missing(string path) => Assert.False(PathCheck.IsDefinitelyMissing(path));

    [Fact]
    public void Removable_drives_and_system32_redirection_are_respected()
    {
        Assert.False(PathCheck.IsDefinitelyMissing(@"E:\app.exe", _ => false, root => root != @"E:\"));
        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        string wow = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);
        Assert.False(PathCheck.IsDefinitelyMissing(Path.Combine(sys32, "only32.dll"), p => p == Path.Combine(wow, "only32.dll"), _ => true));
        Assert.True(PathCheck.IsDefinitelyMissing(Gone));
    }

    [Fact]
    public void Scanning_this_pc_is_read_only_and_works() => Assert.NotNull(new RegistryScanner().Scan());
}
