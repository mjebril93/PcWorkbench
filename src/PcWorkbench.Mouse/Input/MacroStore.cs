namespace PcWorkbench.Mouse.Input;

/// <summary>Saves macros as plain-text scripts, one file per macro.</summary>
public sealed class MacroStore
{
    private const string Extension = ".macro.txt";

    private readonly string _directory;

    public MacroStore(string directory)
    {
        _directory = directory;
    }

    /// <summary>%AppData%\MouseMaster\Macros</summary>
    public static MacroStore CreateDefault() => new(Path.Combine(AppInfo.DataDirectory, "Macros"));

    public IReadOnlyList<string> List()
    {
        if (!Directory.Exists(_directory))
            return [];
        return Directory.EnumerateFiles(_directory, "*" + Extension)
            .Select(f => Path.GetFileName(f))
            .OfType<string>()
            .Select(f => f[..^Extension.Length])
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Returns the script text. Throws <see cref="FileNotFoundException"/> if missing.</summary>
    public string LoadScript(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Macro '{name}' does not exist.", path);
        return File.ReadAllText(path);
    }

    /// <summary>Saves the script. Throws <see cref="FormatException"/> if it isn't a valid macro.</summary>
    public void Save(string name, string script)
    {
        var path = PathFor(name);
        Macro.Parse(script);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(path, script);
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        if (File.Exists(path))
            File.Delete(path);
    }

    /// <summary>Loads every macro that parses. Broken files are skipped and named in <paramref name="errors"/>.</summary>
    public IReadOnlyDictionary<string, Macro> LoadAll(out IReadOnlyList<string> errors)
    {
        var macros = new Dictionary<string, Macro>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var name in List())
        {
            if (Macro.TryParse(LoadScript(name), out var macro, out var error))
                macros[name] = macro!;
            else
                problems.Add($"Macro '{name}': {error}");
        }
        errors = problems;
        return macros;
    }

    private string PathFor(string name)
    {
        if (!FileNames.IsValid(name))
            throw new ArgumentException($"'{name}' is not a valid macro name.", nameof(name));
        return Path.Combine(_directory, name + Extension);
    }
}
