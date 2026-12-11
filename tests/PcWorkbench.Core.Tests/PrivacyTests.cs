using Microsoft.Win32;
using PcWorkbench.Core.Privacy;
using PcWorkbench.Core.Sentinel;

namespace PcWorkbench.Core.Tests;

/// <summary>Builds a fake ConsentStore in a scratch HKCU key; the real one is never touched.</summary>
public sealed class PrivacyTests : IDisposable
{
    private const string Root = @"Software\PcWorkbenchTests";
    private readonly string _store = $@"{Root}\Privacy{Guid.NewGuid():N}";

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_store, throwOnMissingSubKey: false);
        using var parent = Registry.CurrentUser.OpenSubKey(Root);
        if (parent is { SubKeyCount: 0, ValueCount: 0 }) Registry.CurrentUser.DeleteSubKey(Root, false);
    }

    private void Use(string capability, string sub, DateTime? start, DateTime? stop, bool nonPackaged)
    {
        string path = nonPackaged ? $@"{_store}\{capability}\NonPackaged\{sub}" : $@"{_store}\{capability}\{sub}";
        using var k = Registry.CurrentUser.CreateSubKey(path);
        k.SetValue("Value", "Allow");
        if (start is { } s) k.SetValue("LastUsedTimeStart", s.ToFileTime(), RegistryValueKind.QWord);
        k.SetValue("LastUsedTimeStop", stop?.ToFileTime() ?? 0L, RegistryValueKind.QWord);
    }

    [Fact]
    public void Reads_desktop_and_store_apps_newest_first_with_in_use_on_top()
    {
        var now = DateTime.Now;
        Use("microphone", @"C:#Games#Some Game#game.exe", now.AddDays(-3), now.AddDays(-3).AddMinutes(20), nonPackaged: true);
        Use("webcam", "Microsoft.WindowsCamera_8wekyb3d8bbwe", now.AddHours(-1), now.AddMinutes(-50), nonPackaged: false);
        Use("microphone", @"C:#Apps#chat.exe", now.AddMinutes(-5), null, nonPackaged: true);   // still recording
        Use("location", "Allowed.But_never", null, null, nonPackaged: false);                   // never used: skipped

        var uses = PrivacyRadar.Read(Registry.CurrentUser, _store);

        Assert.Equal(3, uses.Count);
        Assert.True(uses[0].InUse);
        Assert.Equal("chat", uses[0].AppName);
        Assert.Equal(@"C:\Apps\chat.exe", uses[0].Path);
        Assert.Equal("Camera", uses[1].AppName);
        Assert.True(uses[1].IsStoreApp);
        Assert.Equal("camera", uses[1].Capability.Name);
        Assert.Equal("game", uses[2].AppName);
        Assert.StartsWith("microphone|NonPackaged#", uses[2].Key);
    }

    [Fact]
    public void Missing_store_reads_as_empty() =>
        Assert.Empty(PrivacyRadar.Read(Registry.CurrentUser, _store + @"\nothing"));

    [Theory]
    [InlineData("Microsoft.WindowsCamera_8wekyb3d8bbwe", "Camera")]
    [InlineData("Microsoft.ScreenSketch_8wekyb3d8bbwe", "Snipping Tool")]
    [InlineData("SomeVendor.CoolRecorder_abc123", "Cool Recorder")]
    [InlineData("windows.immersivecontrolpanel_cw5n1h2txyewy", "Windows Settings")]
    public void Store_app_names(string family, string expected) => Assert.Equal(expected, PrivacyRadar.StoreAppName(family));

    [Theory]
    [InlineData("DriveBeyondHorizons-Win64-Shipping", "Drive Beyond Horizons")]
    [InlineData("Vein-Win64-Test", "Vein")]
    [InlineData("FSD-Win64-Shipping", "FSD")]
    [InlineData("reactivedrop", "reactivedrop")]
    [InlineData("NFS13", "NFS13")]
    public void Game_exe_names_are_tidied(string exe, string expected) => Assert.Equal(expected, PrivacyRadar.TidyExeName(exe));

    [Fact]
    public void When_reads_naturally()
    {
        var now = new DateTime(2026, 6, 10, 15, 0, 0);
        CapabilityUse At(DateTime t, bool inUse = false) => new(PrivacyRadar.Microphone, "k", "a", null, true, t, t, inUse);
        Assert.Equal("in use now", PrivacyRadar.When(At(now, inUse: true), now));
        Assert.Equal("5 min ago", PrivacyRadar.When(At(now.AddMinutes(-5)), now));
        Assert.Equal("today 09:30", PrivacyRadar.When(At(new DateTime(2026, 6, 10, 9, 30, 0)), now));
        Assert.Equal("yesterday 21:14", PrivacyRadar.When(At(new DateTime(2026, 6, 9, 21, 14, 0)), now));
        Assert.Equal("3 Mar 2025", PrivacyRadar.When(At(new DateTime(2025, 3, 3)), now));
    }

    [Fact]
    public void Sentinel_reports_a_new_app_using_the_camera()
    {
        var before = new List<WatchedItem> { new(WatchKind.Privacy, "microphone|NonPackaged#C:#a.exe", "A", @"C:\a.exe") };
        var after = before.Append(new WatchedItem(WatchKind.Privacy, "webcam|NonPackaged#C:#spy.exe", "Spy", @"C:\spy.exe")).ToList();
        var change = Assert.Single(SentinelDiff.Compare(WatchKind.Privacy, before, after, DateTime.Now));
        Assert.Equal("New app used your camera", change.Title);
        Assert.True(change.IsNotable);
    }
}
