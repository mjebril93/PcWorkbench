using System.Globalization;
using System.Text.Json;

namespace PcWorkbench.Core.Energy;

/// <summary>
/// Daily energy totals in one small file (%LOCALAPPDATA%\PcWorkbench\energy.json), kept for <see cref="KeepDays"/> days.
/// Saved at most every few minutes; a damaged file starts fresh rather than failing.
/// </summary>
public sealed class EnergyStore
{
    public const int KeepDays = 366;
    private static readonly TimeSpan SaveEvery = TimeSpan.FromMinutes(5);
    private readonly string? _path;
    private readonly Lock _lock = new();
    private readonly SortedDictionary<string, DayEnergy> _days = new(StringComparer.Ordinal);
    private DateTime _savedAt = DateTime.MinValue;
    private bool _dirty;

    public EnergyStore(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            foreach (var d in JsonSerializer.Deserialize<List<DayEnergy>>(File.ReadAllText(path)) ?? [])
            {
                d.Programs = new Dictionary<string, double>(d.Programs, StringComparer.OrdinalIgnoreCase);
                _days[d.Date] = d;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    public static string Key(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public void Add(MinuteEnergy m)
    {
        lock (_lock)
        {
            string key = Key(m.Time);
            if (!_days.TryGetValue(key, out var day)) _days[key] = day = new DayEnergy { Date = key };
            day.Add(m);
            _dirty = true;
            if (m.Time - _savedAt >= SaveEvery) Save(m.Time);
        }
    }

    /// <summary>Copies of the days from <paramref name="from"/> on (inclusive), oldest first.</summary>
    public IReadOnlyList<DayEnergy> Days(DateTime from)
    {
        string first = Key(from);
        lock (_lock)
            return _days.Values.Where(d => string.CompareOrdinal(d.Date, first) >= 0)
                .Select(d => new DayEnergy
                {
                    Date = d.Date, Minutes = d.Minutes, MeasuredMinutes = d.MeasuredMinutes, IdleWh = d.IdleWh, WorkingWh = d.WorkingWh,
                    GamingWh = d.GamingWh, Programs = new Dictionary<string, double>(d.Programs, StringComparer.OrdinalIgnoreCase),
                }).ToList();
    }

    public void Save(DateTime? now = null)
    {
        lock (_lock)
        {
            var t = now ?? DateTime.Now;
            _savedAt = t;
            string oldest = Key(t.AddDays(-KeepDays));
            foreach (var key in _days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList())
            {
                _days.Remove(key);
                _dirty = true;
            }
            if (_path is null || !_dirty) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_days.Values.ToList()));
                File.Move(tmp, _path, overwrite: true);
                _dirty = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void DeleteAll()
    {
        lock (_lock)
        {
            _days.Clear();
            _dirty = false;
            try { if (_path is not null) File.Delete(_path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
