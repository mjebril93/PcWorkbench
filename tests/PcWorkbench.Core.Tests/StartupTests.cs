using Microsoft.Win32;
using PcWorkbench.Core.Startup;

namespace PcWorkbench.Core.Tests;

public class StartupApprovedValueTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData(new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x03, 0, 0, 0, 0x89, 0x34, 0xB7, 0x3C, 0xAF, 0x5E, 0xDB, 0x01 }, false)]
    public void Reads_enabled_flag(byte[]? value, bool expected) => Assert.Equal(expected, StartupApprovedValue.IsEnabled(value));

    [Fact]
    public void Creates_task_manager_compatible_values()
    {
        var when = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, StartupApprovedValue.Create(true, when));

        var disabled = StartupApprovedValue.Create(false, when);
        Assert.Equal(12, disabled.Length);
        Assert.Equal(3, disabled[0]);
        Assert.Equal(when, DateTime.FromFileTimeUtc(BitConverter.ToInt64(disabled, 4)));
    }
}

public class CommandLineTests
{
    private static readonly HashSet<string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        @"C:\Program Files\Steam\steam.exe",
        @"C:\Tools\app.exe",
        @"C:\Windows\System32\rundll32.exe",
    };

    [Theory]
    [InlineData("\"C:\\Program Files\\Steam\\steam.exe\" -silent", @"C:\Program Files\Steam\steam.exe")]
    [InlineData(@"C:\Program Files\Steam\steam.exe -silent", @"C:\Program Files\Steam\steam.exe")]
    [InlineData(@"C:\Tools\app.exe", @"C:\Tools\app.exe")]
    [InlineData(@"C:\Tools\app --tray", @"C:\Tools\app.exe")]
    [InlineData(@"C:\Windows\System32\rundll32.exe shell32.dll,Foo", @"C:\Windows\System32\rundll32.exe")]
    [InlineData(@"C:\Missing\thing.exe", null)]
    [InlineData("", null)]
    [InlineData("rundll32.exe shell32.dll,Foo", @"C:\Windows\System32\rundll32.exe")]
    [InlineData("rundll32 shell32.dll,Foo", @"C:\Windows\System32\rundll32.exe")]
    public void Extracts_executable(string command, string? expected) =>
        Assert.Equal(expected, CommandLine.ExtractExecutable(command, Files.Contains, [@"C:\Windows\System32"]));
}

/// <summary>Round-trips a throwaway HKCU Run entry through the real registry, then removes every trace of it.</summary>
public sealed class StartupManagerRegistryTests : IDisposable
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRunPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private readonly string _name = "PcWorkbenchTest_" + Guid.NewGuid().ToString("N")[..8];

    public StartupManagerRegistryTests()
    {
        using var run = Registry.CurrentUser.CreateSubKey(RunPath, true);
        run.SetValue(_name, "\"C:\\Windows\\System32\\notepad.exe\" /nothing");
    }

    public void Dispose()
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunPath, true)) run?.DeleteValue(_name, false);
        using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedRunPath, true)) approved?.DeleteValue(_name, false);
    }

    [Fact]
    public void Lists_disables_and_reenables_a_user_run_entry()
    {
        var manager = new StartupManager();

        var entry = Assert.Single(manager.GetEntries(), e => e.Name == _name);
        Assert.Equal(StartupSource.RegistryUser, entry.Source);
        Assert.True(entry.IsEnabled);
        Assert.Equal(@"C:\Windows\System32\notepad.exe", entry.ExecutablePath, ignoreCase: true);
        Assert.False(string.IsNullOrEmpty(entry.Publisher));

        manager.SetEnabled(entry, false);
        Assert.False(manager.GetEntries().Single(e => e.Name == _name).IsEnabled);
        using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedRunPath))
            Assert.Equal(3, ((byte[])approved!.GetValue(_name)!)[0]);

        manager.SetEnabled(entry, true);
        Assert.True(manager.GetEntries().Single(e => e.Name == _name).IsEnabled);

        // The command itself was never touched.
        using var run = Registry.CurrentUser.OpenSubKey(RunPath);
        Assert.Equal("\"C:\\Windows\\System32\\notepad.exe\" /nothing", run!.GetValue(_name));
    }
}
