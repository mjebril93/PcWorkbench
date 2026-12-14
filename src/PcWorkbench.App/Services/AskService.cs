using System.IO;
using System.Runtime.CompilerServices;
using PcWorkbench.Core.Ask;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Crashes;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Services;

/// <summary>
/// "Ask your PC": gathers PcWorkbench's own facts for a question and has the local model put them into words.
/// Nothing is sent online; the model runs on this PC and is unloaded after a minute.
/// </summary>
public sealed class AskService : IDisposable
{
    private readonly ISettingsStore _settings;
    private readonly TimelineStore _timeline;
    private readonly IHardwareMonitorService _monitor;
    private readonly ConnectionService _connections;
    private readonly CrashService _crashes;
    private readonly EnergyRecorder _energy;
    private readonly GameWatcher _games;
    private readonly CoolingWatcher _cooling;
    private readonly IBatteryService _batteries;
    private readonly SentinelEngine _sentinel;
    private readonly RemoteServer _remote;
    private readonly BootService _boot;
    private readonly AiEngine _engine = new();
    private AiCatalog.PcSetup? _setup;

    public AskService(ISettingsStore settings, TimelineStore timeline, IHardwareMonitorService monitor, ConnectionService connections,
        CrashService crashes, EnergyRecorder energy, GameWatcher games, CoolingWatcher cooling, IBatteryService batteries,
        SentinelEngine sentinel, RemoteServer remote, BootService boot)
    {
        _sentinel = sentinel;
        _remote = remote;
        _boot = boot;
        _settings = settings;
        _timeline = timeline;
        _monitor = monitor;
        _connections = connections;
        _crashes = crashes;
        _energy = energy;
        _games = games;
        _cooling = cooling;
        _batteries = batteries;
        string folder = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
            ? Path.Combine(dir, "ai")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "ai");
        Installer = new AiInstaller(folder);
    }

    public AiInstaller Installer { get; }

    /// <summary>The model the user chose, if it's downloaded.</summary>
    public AiModel? Model => AiCatalog.Find(_settings.Current.AiModel) is { } m && Installer.IsInstalled(m) && Installer.CpuEngineInstalled ? m : null;
    public bool IsReady => Model is not null;
    public bool UsingGraphicsCard => _engine.UsingGraphicsCard;

    public AiCatalog.PcSetup Setup => _setup ??= new AiCatalog.PcSetup(
        SystemInfoService.ReadMemory().Total / (1024.0 * 1024 * 1024),
        ReadGraphicsCards().FirstOrDefault(AiCatalog.IsDedicated) ?? ReadGraphicsCards().FirstOrDefault(),
        _batteries.HasBattery);

    private static IReadOnlyList<string> ReadGraphicsCards()
    {
        try
        {
            return Wmi.Query(@"root\cimv2", "SELECT Name FROM Win32_VideoController", m => m.Str("Name") ?? "").Where(n => n.Length > 0).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public bool HasGraphicsCard => AiCatalog.IsDedicated(Setup.GraphicsCard);

    /// <summary>The fact lines for a question (also shown under the answer, so the user can see where it came from).</summary>
    public async Task<IReadOnlyList<string>> GatherAsync(string question, CancellationToken ct = default)
    {
        var now = DateTime.Now;
        var topics = AskRouter.Topics(question);
        var period = AskRouter.Period(question, now);
        var facts = new List<string>();
        var head = _monitor.Latest.Headline;

        if (topics.HasFlag(AskTopic.Crashes) || topics.HasFlag(AskTopic.Overview))
        {
            if (!_crashes.HasData) await _crashes.RefreshAsync();
        }

        await Task.Run(() =>
        {
            IReadOnlyList<TimelineSample>? samples = null;
            IReadOnlyList<TimelineSample> Samples()
            {
                if (samples is not null) return samples;
                var days = new List<TimelineSample>();
                for (var d = period.From.Date; d <= period.To.Date; d = d.AddDays(1)) days.AddRange(_timeline.ReadDay(d));
                if (period.IsNow && days.Count == 0) days.AddRange(_timeline.ReadDay(now.Date.AddDays(-1)));
                return samples = days;
            }
            TimelineSample? Latest() => _timeline.ReadDay(now.Date).LastOrDefault() ?? _timeline.ReadDay(now.Date.AddDays(-1)).LastOrDefault();
            var cooling = _cooling.Verdicts.Where(v => v.Status is CoolingStatus.Watch or CoolingStatus.CheckCooling).Select(v => $"{v.Title}. {v.Text}");
            var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => (d.Name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)).ToList();

            if (topics.HasFlag(AskTopic.Slowdown)) facts.AddRange(AskFacts.Slowdown(Samples(), period));
            if (topics.HasFlag(AskTopic.Temperature)) facts.AddRange(AskFacts.Temperature(Samples(), period, head.CpuTemp, head.GpuTemp, cooling));
            if (topics.HasFlag(AskTopic.Memory)) facts.AddRange(AskFacts.Memory(Latest()));
            if (topics.HasFlag(AskTopic.Storage)) facts.AddRange(AskFacts.Storage(drives));
            if (topics.HasFlag(AskTopic.Internet)) facts.AddRange(AskFacts.Internet(_connections.ReadRecent(), _connections.IsCounting));
            if (topics.HasFlag(AskTopic.Crashes)) facts.AddRange(AskFacts.Crashes(_crashes.Since(now.AddDays(-30)), _crashes.GraphicsDriver));
            if (topics.HasFlag(AskTopic.Power))
                facts.AddRange(AskFacts.Power(_energy.Store.Days(now.Date.AddDays(-62)), now, _energy.Price, _energy.Currency, _energy.NowWatts(_monitor.Latest)));
            if (topics.HasFlag(AskTopic.Games)) facts.AddRange(AskFacts.Games(_games.Store.All, _games.NowPlaying));
            if (topics.HasFlag(AskTopic.Changes))
            {
                // "What changed?" with no time in it means the last week, not the last day.
                var changesPeriod = period.Label is "the last 24 hours" or "right now" ? new AskPeriod(now.Date.AddDays(-6), now, "the last 7 days") : period;
                facts.AddRange(AskFacts.Changes(SentinelExplainer.Group(_sentinel.Changes), changesPeriod, e => SentinelExplainer.Explain(e),
                    e => e.Renewed ? $"{char.ToUpperInvariant(WatchKind.Label(e.Change.Kind)[0])}{WatchKind.Label(e.Change.Kind)[1..]} renewed" : e.Change.Title));
            }
            if (topics.HasFlag(AskTopic.Remote))
                facts.AddRange(AskFacts.Remote(_settings.Current.RemoteEnabled, _remote.IsRunning, _remote.Devices.All,
                    _settings.Current.RemoteEnabled && PcWorkbench.Core.Remote.RemoteNetwork.OnPublicNetwork(), now));
            if (topics.HasFlag(AskTopic.Boot)) facts.AddRange(AskFacts.Boot(_boot.Get(), BootService.CanRead, now));
            if (topics.HasFlag(AskTopic.Overview))
                facts.AddRange(AskFacts.Overview(Latest(), head.CpuTemp, head.GpuTemp,
                    CrashExplainer.Summarize(_crashes.Since(now.AddDays(-7)), "this week", _crashes.GraphicsDriver), drives, cooling));
        }, ct);
        return facts.Distinct().ToList();
    }

    /// <summary>Streams the answer. Throws if no model is set up.</summary>
    public async IAsyncEnumerable<string> AnswerAsync(string question, IReadOnlyList<string> facts, [EnumeratorCancellation] CancellationToken ct = default)
    {
        var model = Model ?? throw new InvalidOperationException("Ask your PC isn't set up yet.");
        AiEngine.Configure(Installer.EngineFolder, Installer.GpuEngineInstalled);
        string prompt = AskPrompt.Build(question, facts);
        // Loading the model and thinking happen off the UI thread.
        var channel = System.Threading.Channels.Channel.CreateUnbounded<string>();
        var work = Task.Run(async () =>
        {
            try
            {
                await foreach (var piece in _engine.AskAsync(Installer.ModelPath(model), prompt, ct: ct)) await channel.Writer.WriteAsync(piece, ct);
                channel.Writer.Complete();
            }
            catch (Exception e)
            {
                channel.Writer.Complete(e);
            }
        }, ct);
        await foreach (var piece in channel.Reader.ReadAllAsync(ct)) yield return piece;
        await work;
    }

    /// <summary>Short answers above web search results are on (and possible).</summary>
    public bool WebAnswersOn => IsReady && _settings.Current.AiWebAnswers;

    /// <summary>A one- or two-sentence answer from web results, written on this PC; null when the results don't answer it.</summary>
    public async Task<string?> WebAnswerAsync(string search, PcWorkbench.Core.CommandBar.WebResult result, CancellationToken ct = default)
    {
        var model = Model;
        if (model is null || (result.Answer is null && result.Links.Count == 0)) return null;
        AiEngine.Configure(Installer.EngineFolder, Installer.GpuEngineInstalled);
        string prompt = AskPrompt.BuildWeb(search, result);
        return await Task.Run(async () =>
        {
            var sb = new System.Text.StringBuilder();
            await foreach (var piece in _engine.AskAsync(Installer.ModelPath(model), prompt, maxTokens: 110, ct: ct, temperature: 0.1f)) sb.Append(piece);
            return AskPrompt.CleanWeb(sb.ToString());
        }, ct);
    }

    public void Dispose() => _engine.Dispose();
}
