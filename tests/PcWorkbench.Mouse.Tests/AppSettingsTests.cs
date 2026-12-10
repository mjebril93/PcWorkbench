namespace PcWorkbench.Mouse.Tests;

public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mm-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Missing_ReturnsDefaults()
    {
        var settings = new AppSettingsStore(Path.Combine(_dir, "settings.json")).Load();
        Assert.True(settings.CloseToTray);
        Assert.Null(settings.ActiveProfile);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new AppSettingsStore(Path.Combine(_dir, "settings.json"));
        store.Save(new AppSettings
        {
            CloseToTray = false,
            ActiveProfile = "Gaming",
            AutoSwitch = true,
            AppRules = [new AppRule("game.exe", "Gaming")],
            DefaultProfile = "Work",
            CycleHotkey = "Ctrl+Alt+P",
        });

        var loaded = store.Load();

        Assert.False(loaded.CloseToTray);
        Assert.Equal("Gaming", loaded.ActiveProfile);
        Assert.True(loaded.AutoSwitch);
        Assert.Equal(new[] { new AppRule("game.exe", "Gaming") }, loaded.AppRules);
        Assert.Equal("Work", loaded.DefaultProfile);
        Assert.Equal("Ctrl+Alt+P", loaded.CycleHotkey);
        Assert.False(File.Exists(Path.Combine(_dir, "settings.json.tmp")));
    }
}
