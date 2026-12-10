using System.Text.Json;

namespace PcWorkbench.Core.Settings;

public interface ISettingsStore
{
    AppSettings Current { get; }
    event EventHandler<AppSettings>? Changed;
    void Update(Action<AppSettings> change);
}

/// <summary>
/// Keeps settings in %APPDATA%\PcWorkbench\settings.json (or the PCWORKBENCH_SETTINGS_DIR folder, used by tests).
/// A missing or broken file just means defaults.
/// </summary>
public sealed class SettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly Lock _lock = new();

    public SettingsStore(string? folder = null)
    {
        folder ??= Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR")
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PcWorkbench");
        _path = Path.Combine(folder, "settings.json");
        Current = Load(_path);
    }

    public AppSettings Current { get; private set; }

    public event EventHandler<AppSettings>? Changed;

    public void Update(Action<AppSettings> change)
    {
        AppSettings next;
        lock (_lock)
        {
            next = Current.Clone();
            change(next);
            Current = next;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(next, Json));
            File.Move(tmp, _path, overwrite: true); // atomic replace: never leaves a half-written file
        }
        Changed?.Invoke(this, next);
    }

    private static AppSettings Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }
}
