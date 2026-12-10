using PcWorkbench.Mouse.Input;
using PcWorkbench.Mouse.Profiles;

namespace PcWorkbench.Mouse.Tests;

public sealed class ProfileSwitcherTests : IDisposable
{
    private sealed class FakeSettings : IMouseSettingsProvider
    {
        public MouseSettings Current { get; set; } = new();
        public int ApplyCount { get; private set; }

        public MouseSettings Read() => Current;

        public void Apply(MouseSettings settings)
        {
            Current = settings;
            ApplyCount++;
        }
    }

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mm-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeSettings _settings = new();
    private readonly ProfileStore _profiles;
    private readonly MappingStore _mappings;
    private readonly RemapEngine _engine = new();
    private readonly ProfileSwitcher _switcher;

    public ProfileSwitcherTests()
    {
        _profiles = new ProfileStore(Path.Combine(_dir, "Profiles"));
        _mappings = new MappingStore(Path.Combine(_dir, "mappings.json"));
        _switcher = new ProfileSwitcher(_profiles, _settings, _mappings, _engine);
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void SaveCurrent_CapturesSettingsAndMappings()
    {
        _settings.Current = new MouseSettings { PointerSpeed = 15 };
        _mappings.Save(new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Disabled) } });

        _switcher.SaveCurrent("Gaming");

        var saved = _profiles.Load("Gaming");
        Assert.Equal(15, saved.Settings.PointerSpeed);
        Assert.Equal(ActionKind.Disabled, saved.Buttons!.For(MouseButton.Back).Kind);
    }

    [Fact]
    public void Apply_SetsSettings_SavesAndActivatesMappings()
    {
        var buttons = new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Disabled) } };
        _profiles.Save("Gaming", new Profile(new MouseSettings { PointerSpeed = 4 }, buttons));

        _switcher.Apply("Gaming");

        Assert.Equal(4, _settings.Current.PointerSpeed);
        Assert.True(_mappings.Load().Enabled);
        Assert.True(_engine.Handle(MouseButton.Back, true).Suppress);
    }

    [Fact]
    public void Apply_OldProfile_LeavesMappingsAlone()
    {
        _mappings.Save(new MappingSet { Enabled = true });
        _profiles.Save("Old", new Profile(new MouseSettings { PointerSpeed = 6 }));

        _switcher.Apply("Old");

        Assert.Equal(6, _settings.Current.PointerSpeed);
        Assert.True(_mappings.Load().Enabled);
    }

    [Fact]
    public void Apply_MissingMacro_ChangesNothing()
    {
        var buttons = new MappingSet { Enabled = true, Buttons = { [MouseButton.Back] = new ButtonAction(ActionKind.Macro, "Gone") } };
        _profiles.Save("Broken", new Profile(new MouseSettings { PointerSpeed = 3 }, buttons));

        Assert.Throws<ArgumentException>(() => _switcher.Apply("Broken"));

        Assert.Equal(0, _settings.ApplyCount);
        Assert.False(_mappings.Load().Enabled);
    }
}
