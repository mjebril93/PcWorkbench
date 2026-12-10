namespace PcWorkbench.Mouse.Input;

/// <summary>Saves the active <see cref="MappingSet"/> as one JSON file.</summary>
public sealed class MappingStore
{
    private readonly string _path;

    public MappingStore(string path)
    {
        _path = path;
    }

    /// <summary>%AppData%\MouseMaster\mappings.json</summary>
    public static MappingStore CreateDefault() => new(Path.Combine(AppInfo.DataDirectory, "mappings.json"));

    /// <summary>Loads the saved mappings, or an empty, disabled set if none are saved.</summary>
    public MappingSet Load() => JsonFile.Read<MappingSet>(_path) ?? new MappingSet();

    public void Save(MappingSet mappings) => JsonFile.Write(_path, mappings);
}
