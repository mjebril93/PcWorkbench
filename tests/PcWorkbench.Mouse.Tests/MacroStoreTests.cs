using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public sealed class MacroStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly MacroStore _store;

    public MacroStoreTests() => _store = new MacroStore(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SaveListLoadDelete()
    {
        _store.Save("Copy", "down Ctrl\npress C\nup Ctrl");

        Assert.Equal(new[] { "Copy" }, _store.List());
        Assert.Equal("down Ctrl\npress C\nup Ctrl", _store.LoadScript("Copy"));

        _store.Delete("Copy");
        Assert.Empty(_store.List());
    }

    [Fact]
    public void Save_InvalidScript_ThrowsAndWritesNothing()
    {
        Assert.Throws<FormatException>(() => _store.Save("Bad", "down Ctrl"));
        Assert.Empty(_store.List());
    }

    [Fact]
    public void Save_InvalidName_Throws() =>
        Assert.Throws<ArgumentException>(() => _store.Save("a/b", "press A"));

    [Fact]
    public void LoadAll_SkipsBrokenFiles()
    {
        _store.Save("Good", "press A");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "Broken.macro.txt"), "down Ctrl");

        var macros = _store.LoadAll(out var errors);

        Assert.True(macros.ContainsKey("good"));
        Assert.False(macros.ContainsKey("Broken"));
        Assert.Single(errors);
    }
}
