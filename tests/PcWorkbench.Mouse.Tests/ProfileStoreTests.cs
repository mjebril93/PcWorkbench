using PcWorkbench.Mouse;
using PcWorkbench.Mouse.Input;
using PcWorkbench.Mouse.Profiles;

namespace PcWorkbench.Mouse.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly ProfileStore _store;

    public ProfileStoreTests() => _store = new ProfileStore(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void List_MissingFolder_IsEmpty() => Assert.Empty(_store.List());

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var settings = new MouseSettings
        {
            PointerSpeed = 14,
            EnhancePointerPrecision = false,
            ScrollLines = MouseSettings.ScrollOneScreen,
            SwapButtons = true,
            DoubleClickTimeMs = 350,
        };

        _store.Save("Gaming", new Profile(settings));

        Assert.Equal(new Profile(settings), _store.Load("Gaming"));
        Assert.Equal(new[] { "Gaming" }, _store.List());
    }

    [Fact]
    public void Delete_RemovesProfile()
    {
        _store.Save("Work", new Profile(new MouseSettings()));
        _store.Delete("Work");
        Assert.Empty(_store.List());
    }

    [Fact]
    public void Load_Missing_Throws() =>
        Assert.Throws<FileNotFoundException>(() => _store.Load("Nope"));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" padded")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    public void InvalidNames_AreRejected(string name) =>
        Assert.Throws<ArgumentException>(() => _store.Save(name, new Profile(new MouseSettings())));

    [Fact]
    public void SaveThenLoad_WithButtons()
    {
        var buttons = new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Keys, "Ctrl+T") } };
        _store.Save("Browse", new Profile(new MouseSettings(), buttons));

        var loaded = _store.Load("Browse");

        Assert.NotNull(loaded.Buttons);
        Assert.True(loaded.Buttons.Enabled);
        Assert.Equal(new ButtonAction(ActionKind.Keys, "Ctrl+T"), loaded.Buttons.For(MouseButton.Back));
    }

    [Fact]
    public void Load_Phase1Profile_HasSettingsAndNoButtons()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "Old.json"), """
            { "PointerSpeed": 7, "EnhancePointerPrecision": false, "ScrollLines": 5, "SwapButtons": false, "DoubleClickTimeMs": 400 }
            """);

        var profile = _store.Load("Old");

        Assert.Equal(7, profile.Settings.PointerSpeed);
        Assert.Equal(5, profile.Settings.ScrollLines);
        Assert.Null(profile.Buttons);
    }
}
