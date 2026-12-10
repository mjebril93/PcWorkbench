using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Tests;

public sealed class MappingStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mm-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void Load_Missing_ReturnsDisabledEmptySet()
    {
        var set = new MappingStore(Path.Combine(_dir, "mappings.json")).Load();
        Assert.False(set.Enabled);
        Assert.Empty(set.Buttons);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new MappingStore(Path.Combine(_dir, "mappings.json"));
        store.Save(new MappingSet
        {
            Enabled = true,
            Buttons =
            {
                [MouseButton.Back] = new ButtonAction(ActionKind.Keys, "Ctrl+T"),
                [MouseButton.Forward] = new ButtonAction(ActionKind.Text, "hello"),
            },
        });

        var loaded = store.Load();

        Assert.True(loaded.Enabled);
        Assert.Equal(new ButtonAction(ActionKind.Keys, "Ctrl+T"), loaded.For(MouseButton.Back));
        Assert.Equal(new ButtonAction(ActionKind.Text, "hello"), loaded.For(MouseButton.Forward));
        Assert.Equal(ButtonAction.Default, loaded.For(MouseButton.Middle));
    }

    [Fact]
    public void SavedFile_UsesReadableNames()
    {
        var path = Path.Combine(_dir, "mappings.json");
        new MappingStore(path).Save(new MappingSet { Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Disabled) } });
        var json = File.ReadAllText(path);
        Assert.Contains("\"Back\"", json);
        Assert.Contains("\"Disabled\"", json);
    }
}
