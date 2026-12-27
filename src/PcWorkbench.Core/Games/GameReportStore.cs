using System.Text.Json;

namespace PcWorkbench.Core.Games;

/// <summary>Game reports in one file (%LOCALAPPDATA%\PcWorkbench\games.json), newest first, keeping the last <see cref="Keep"/>.</summary>
public sealed class GameReportStore
{
    public const int Keep = 200;
    private readonly string? _path;
    private readonly Lock _lock = new();
    private List<GameReport> _reports = [];

    public GameReportStore(string? path)
    {
        _path = path;
        try
        {
            if (path is not null && File.Exists(path))
                _reports = JsonSerializer.Deserialize<List<GameReport>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public event EventHandler? Changed;

    public IReadOnlyList<GameReport> All
    {
        get { lock (_lock) return _reports.OrderByDescending(r => r.Start).ToList(); }
    }

    public GameReport? Find(string id)
    {
        lock (_lock) return _reports.FirstOrDefault(r => r.Id == id);
    }

    public void Add(GameReport report)
    {
        lock (_lock)
        {
            _reports.Insert(0, report);
            _reports = _reports.OrderByDescending(r => r.Start).Take(Keep).ToList();
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            _reports.RemoveAll(r => r.Id == id);
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>"Not a game": removes every report for that program.</summary>
    public void RemoveProgram(string path)
    {
        lock (_lock)
        {
            _reports.RemoveAll(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The user renamed a game: its reports get the new name too.</summary>
    public void Rename(Func<string, bool> program, string name)
    {
        lock (_lock)
        {
            var mine = _reports.Where(r => r.Name != name && program(r.Path)).ToList();
            if (mine.Count == 0) return;
            foreach (var r in mine) r.Name = name;
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_reports));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
