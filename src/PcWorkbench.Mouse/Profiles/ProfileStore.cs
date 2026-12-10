using System.Text.Json;

namespace PcWorkbench.Mouse.Profiles;

/// <summary>Saves named <see cref="Profile"/>s as JSON files in one folder.</summary>
public sealed class ProfileStore
{
    private const string Extension = ".json";

    private readonly string _directory;

    public ProfileStore(string directory)
    {
        _directory = directory;
    }

    /// <summary>The default location: %AppData%\MouseMaster\Profiles. Nothing is stored anywhere else.</summary>
    public static ProfileStore CreateDefault() => new(Path.Combine(AppInfo.DataDirectory, "Profiles"));

    public IReadOnlyList<string> List()
    {
        if (!Directory.Exists(_directory))
            return [];
        return Directory.EnumerateFiles(_directory, "*" + Extension)
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .OfType<string>()
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void Save(string name, Profile profile) => JsonFile.Write(PathFor(name), profile);

    /// <summary>Loads a profile. Throws <see cref="FileNotFoundException"/> if it does not exist.</summary>
    public Profile Load(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Profile '{name}' does not exist.", path);

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        // Profiles from Phase 1 hold only the mouse settings, at the top level.
        var profile = doc.RootElement.TryGetProperty(nameof(Profile.Settings), out _)
            ? doc.RootElement.Deserialize<Profile>(JsonFile.Options)
            : new Profile(doc.RootElement.Deserialize<MouseSettings>(JsonFile.Options)
                ?? throw new InvalidDataException($"Profile '{name}' is empty."));
        return profile ?? throw new InvalidDataException($"Profile '{name}' is empty.");
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path))
            File.Delete(path);
    }

    private string PathFor(string name)
    {
        if (!FileNames.IsValid(name))
            throw new ArgumentException($"'{name}' is not a valid profile name.", nameof(name));
        return Path.Combine(_directory, name + Extension);
    }
}
