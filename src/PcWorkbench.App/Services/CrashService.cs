using System.IO;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.Services;

/// <summary>
/// Shared crash data for the Crashes page, the command bar and the Dashboard: the last 90 days of crashes, read in the
/// background and kept for a minute so typing in the command bar doesn't re-read the event log.
/// </summary>
public sealed class CrashService
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(90);
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime _readAt;

    public CrashService()
    {
        string folder = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench");
        Cache = new DumpAnalysisCache(Path.Combine(folder, "crash-analysis.json"));
        SymbolFolder = Path.Combine(folder, "symbols");
    }

    public DumpAnalysisCache Cache { get; }
    /// <summary>Where the Windows debugger keeps downloaded symbols (can grow to a few hundred MB).</summary>
    public string SymbolFolder { get; }

    public IReadOnlyList<CrashRecord> Records { get; private set; } = [];
    public StabilityScore? Stability { get; private set; }
    /// <summary>The PC's graphics driver, to name the likely culprit of graphics stop codes.</summary>
    public ModuleInfo? GraphicsDriver => (_gpu ??= new Lazy<ModuleInfo?>(() => KnownModules.GraphicsDriverFor(
        Wmi.Query(@"root\cimv2", "SELECT Name FROM Win32_VideoController", m => m.Str("Name") ?? "")))).Value;
    private Lazy<ModuleInfo?>? _gpu;
    public bool HasData => _readAt != default;

    public event EventHandler? Updated;

    /// <summary>Re-reads unless the data is under a minute old (or <paramref name="force"/>).</summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (!force && DateTime.Now - _readAt < Fresh) return;
        await _gate.WaitAsync();
        try
        {
            if (!force && DateTime.Now - _readAt < Fresh) return;
            await Task.Run(() =>
            {
                _ = GraphicsDriver;
                Records = Samples() ?? CrashReader.ReadAll(DateTime.Now - Keep, includeDumps: Elevation.IsElevated, Cache);
                Stability = StabilityScore.Read();
            });
            _readAt = DateTime.Now;
        }
        finally
        {
            _gate.Release();
        }
        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Test copies only: PCWORKBENCH_CRASH_SAMPLES names a JSON file of crash records to show instead of the PC's own.</summary>
    private static IReadOnlyList<CrashRecord>? Samples()
    {
        if (Environment.GetEnvironmentVariable("PCWORKBENCH_CRASH_SAMPLES") is not { Length: > 0 } file || !File.Exists(file)) return null;
        var options = new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        return System.Text.Json.JsonSerializer.Deserialize<List<CrashRecord>>(File.ReadAllText(file), options);
    }

    public IReadOnlyList<CrashRecord> Since(DateTime since) => Records.Where(r => r.Time >= since).ToList();
}
