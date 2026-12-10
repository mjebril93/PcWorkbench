using Microsoft.Win32;
using PcWorkbench.Core.Tweaks;

namespace PcWorkbench.Core.Tests;

/// <summary>Every tweak is redirected under HKCU\Software\PcWorkbenchTests\Tweaks: the real settings are never touched.</summary>
public sealed class TweakTests : IDisposable
{
    private const string Root = @"Software\PcWorkbenchTests\Tweaks";
    private readonly string _backup = Path.Combine(Path.GetTempPath(), "pcwb-tweaks-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly TweakEngine _engine;

    public TweakTests()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Root, false);
        _engine = new TweakEngine(_backup, (hive, path) => (Registry.CurrentUser, $@"{Root}\{hive}\{path}"));
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(Root, false);
        // Remove the shared parent too once no other test class is using it.
        try { Registry.CurrentUser.DeleteSubKey(@"Software\PcWorkbenchTests", false); } catch (InvalidOperationException) { }
        try { File.Delete(_backup); } catch (IOException) { }
    }

    private static RegistryKey Key(RegHive hive, string path) => Registry.CurrentUser.CreateSubKey($@"{Root}\{hive}\{path}");

    private static object? Get(RegHive hive, string path, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"{Root}\{hive}\{path}");
        return k?.GetValue(name);
    }

    private static Tweak Find(string id) => TweakCatalog.All.Single(t => t.Id == id);

    [Fact]
    public void Catalog_ids_are_unique_and_values_well_formed()
    {
        Assert.Equal(TweakCatalog.All.Count, TweakCatalog.All.Select(t => t.Id).Distinct().Count());
        Assert.All(TweakCatalog.All, t =>
        {
            Assert.NotEmpty(t.Values);
            Assert.All(t.Values, v => Assert.True(v.On is int or string));
        });
    }

    [Fact]
    public void Turning_on_then_off_restores_an_existing_value_exactly()
    {
        var t = Find("track-launch");
        var v = t.Values[0];
        using (var k = Key(v.Hive, v.Path)) k.SetValue(v.Name, 7, RegistryValueKind.DWord); // some earlier value

        _engine.Set(t, true);
        Assert.Equal(0, Get(v.Hive, v.Path, v.Name));
        Assert.True(_engine.Read(t).IsOn);

        _engine.Set(t, false);
        Assert.Equal(7, Get(v.Hive, v.Path, v.Name));
        Assert.False(_engine.Read(t).IsOn);
        Assert.False(_engine.HasBackup(t));
    }

    [Fact]
    public void Value_that_did_not_exist_is_deleted_on_revert()
    {
        var t = Find("bing");
        var v = t.Values[0];
        _engine.Set(t, true);
        Assert.Equal(1, Get(v.Hive, v.Path, v.Name));
        _engine.Set(t, false);
        Assert.Null(Get(v.Hive, v.Path, v.Name));
    }

    [Fact]
    public void String_values_round_trip()
    {
        var t = Find("mouse-accel");
        using (var k = Key(RegHive.CurrentUser, @"Control Panel\Mouse"))
        {
            k.SetValue("MouseSpeed", "1");
            k.SetValue("MouseThreshold1", "6");
            k.SetValue("MouseThreshold2", "10");
        }
        _engine.Set(t, true);
        Assert.Equal("0", Get(RegHive.CurrentUser, @"Control Panel\Mouse", "MouseThreshold2"));
        _engine.Set(t, false);
        Assert.Equal("1", Get(RegHive.CurrentUser, @"Control Panel\Mouse", "MouseSpeed"));
        Assert.Equal("6", Get(RegHive.CurrentUser, @"Control Panel\Mouse", "MouseThreshold1"));
        Assert.Equal("10", Get(RegHive.CurrentUser, @"Control Panel\Mouse", "MouseThreshold2"));
    }

    [Fact]
    public void Classic_menu_key_is_removed_entirely_on_revert()
    {
        var t = Find("classic-menu");
        _engine.Set(t, true);
        Assert.Equal("", Get(RegHive.CurrentUser, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", ""));
        Assert.True(_engine.Read(t).IsOn);
        _engine.Set(t, false);
        using var k = Registry.CurrentUser.OpenSubKey($@"{Root}\CurrentUser\Software\Classes\CLSID\{{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}}");
        Assert.Null(k);
    }

    [Fact]
    public void Second_apply_keeps_the_first_backup()
    {
        var t = Find("track-launch");
        var v = t.Values[0];
        using (var k = Key(v.Hive, v.Path)) k.SetValue(v.Name, 1, RegistryValueKind.DWord);
        _engine.Set(t, true);
        _engine.Set(t, true); // must not overwrite the backup with the tweaked value
        _engine.Set(t, false);
        Assert.Equal(1, Get(v.Hive, v.Path, v.Name));
    }

    [Fact]
    public void Partly_applied_is_reported()
    {
        var t = Find("start-recs");
        using (var k = Key(RegHive.CurrentUser, t.Values[0].Path)) k.SetValue(t.Values[0].Name, 0, RegistryValueKind.DWord);
        var s = _engine.Read(t);
        Assert.False(s.IsOn);
        Assert.True(s.IsPartial);
    }

    [Fact]
    public void Off_without_backup_removes_values_back_to_windows_default()
    {
        var t = Find("feedback");
        var v = t.Values[0];
        using (var k = Key(v.Hive, v.Path)) k.SetValue(v.Name, 0, RegistryValueKind.DWord); // set by another tool
        Assert.True(_engine.Read(t).IsOn);
        _engine.Set(t, false);
        Assert.Null(Get(v.Hive, v.Path, v.Name));
    }

    [Fact]
    public void Machine_wide_tweaks_need_admin() =>
        Assert.True(Find("telemetry").NeedsAdmin && !Find("bing").NeedsAdmin);
}
