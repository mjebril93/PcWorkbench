using PcWorkbench.Mouse.Input;

namespace PcWorkbench.Mouse.Profiles;

/// <summary>Saves the current setup as a profile, and applies a profile in one step.</summary>
public sealed class ProfileSwitcher
{
    private readonly ProfileStore _profiles;
    private readonly IMouseSettingsProvider _settings;
    private readonly MappingStore _mappings;
    private readonly RemapEngine _engine;

    public ProfileSwitcher(ProfileStore profiles, IMouseSettingsProvider settings, MappingStore mappings, RemapEngine engine)
    {
        _profiles = profiles;
        _settings = settings;
        _mappings = mappings;
        _engine = engine;
    }

    /// <summary>Saves what is active now: the Windows mouse settings and the saved button mappings.</summary>
    public void SaveCurrent(string name) => _profiles.Save(name, new Profile(_settings.Read(), _mappings.Load()));

    /// <summary>
    /// Applies a profile's settings and mappings. The mappings are checked first (e.g. that their macros
    /// exist), so an invalid profile changes nothing.
    /// </summary>
    public void Apply(string name)
    {
        var profile = _profiles.Load(name);
        var errors = profile.Settings.Validate();
        if (errors.Count > 0)
            throw new InvalidDataException($"Profile '{name}': {string.Join(" ", errors)}");

        if (profile.Buttons is { } buttons)
            _engine.Update(buttons);
        _settings.Apply(profile.Settings);
        if (profile.Buttons is { } saved)
            _mappings.Save(saved);
    }
}
