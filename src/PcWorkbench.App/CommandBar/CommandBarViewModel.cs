using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using PcWorkbench.App.Services;
using PcWorkbench.App.ViewModels;
using PcWorkbench.App.Views.Pages;
using PcWorkbench.Core.Ask;
using PcWorkbench.Core.Battery;
using PcWorkbench.Core.Boot;
using PcWorkbench.Core.CommandBar;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Network;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.Sentinel;
using PcWorkbench.Core.Timeline;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.WinServices;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.CommandBar;

/// <summary>
/// The command bar's brain: turns what you type into a ranked list of pages, answers, actions and apps.
/// Everything that changes the system asks for a second Enter.
/// </summary>
public partial class CommandBarViewModel : ObservableObject
{
    private const int MaxResults = 8;

    private sealed record PageEntry(string Name, Type Page, SymbolRegular Icon, string[] Aliases);

    private static readonly PageEntry[] Pages =
    [
        new("Dashboard", typeof(DashboardPage), SymbolRegular.Home24, ["home", "overview", "system info"]),
        new("Phone remote", typeof(RemotePage), SymbolRegular.Phone24, ["phone", "remote", "control from phone", "qr code", "pair phone", "mobile"]),
        new("Ask your PC", typeof(AskPage), SymbolRegular.BrainCircuit24, ["ask", "ai", "assistant", "question", "local ai", "chat"]),
        new("Hardware monitor", typeof(MonitorPage), SymbolRegular.Temperature24, ["temps", "temperature", "sensors", "fans"]),
        new("Privacy radar", typeof(PrivacyPage), SymbolRegular.Eye24, ["privacy", "microphone", "mic", "camera", "webcam", "location", "spy"]),
        new("Game reports", typeof(GamesPage), SymbolRegular.Games24, ["games", "gaming", "fps", "stutter", "game session", "throttling", "1% low", "installed games", "my games"]),
        new("Power and cost", typeof(PowerPage), SymbolRegular.Flash24, ["power", "electricity", "energy", "kwh", "watts", "power bill", "electricity cost"]),
        new("Connections", typeof(ConnectionsPage), SymbolRegular.Globe24, ["who's my pc talking to", "connections", "firewall", "block app", "bandwidth", "data usage", "countries", "servers"]),
        new("Junk cleaner", typeof(CleanerPage), SymbolRegular.Broom24, ["clean", "junk", "temp files", "cache"]),
        new("Registry cleaner", typeof(RegistryCleanerPage), SymbolRegular.Wrench24, ["registry"]),
        new("Bloatware", typeof(BloatwarePage), SymbolRegular.AppsListDetail24, ["debloat", "remove bloatware", "preinstalled apps", "store apps", "remove copilot", "remove onedrive", "remove xbox", "remove widgets", "reinstall app"]),
        new("Disk usage", typeof(DiskUsagePage), SymbolRegular.DataPie24, ["space", "disk space", "storage", "big files", "folder sizes"]),
        new("Startup apps", typeof(StartupPage), SymbolRegular.Rocket24, ["startup", "boot", "sign-in apps"]),
        new("Timeline", typeof(TimelinePage), SymbolRegular.History24, ["history", "what happened", "why was it slow", "busy moments"]),
        new("Crashes", typeof(CrashesPage), SymbolRegular.ErrorCircle24, ["crash", "blue screen", "bsod", "stop code", "minidump", "reliability", "app crashed", "freeze"]),
        new("Mouse", typeof(MousePage), SymbolRegular.CursorClick24, ["mouse", "pointer speed", "remap buttons", "macros", "mouse profile", "dpi", "scroll speed", "double click"]),
        new("Privacy & tweaks", typeof(TweaksPage), SymbolRegular.ShieldKeyhole24, ["privacy", "tweaks", "telemetry", "bing", "ads", "classic menu", "file extensions", "mouse acceleration"]),
        new("Sentinel", typeof(SentinelPage), SymbolRegular.ShieldCheckmark24, ["changes", "what changed", "watcher", "new startup"]),
        new("Processes", typeof(ProcessesPage), SymbolRegular.TaskListLtr24, ["task manager", "running"]),
        new("Services", typeof(ServicesPage), SymbolRegular.Settings24, ["windows services"]),
        new("Installed apps", typeof(AppsPage), SymbolRegular.Apps24, ["programs", "uninstall", "software"]),
        new("Right-click menu", typeof(ContextMenuPage), SymbolRegular.CursorClick24, ["context menu", "explorer menu"]),
        new("File unlocker", typeof(UnlockerPage), SymbolRegular.LockOpen24, ["locked file", "in use", "can't delete"]),
        new("Drive health", typeof(DriveHealthPage), SymbolRegular.Storage24, ["smart", "ssd", "disk health"]),
        new("Network", typeof(NetworkPage), SymbolRegular.Wifi124, ["wifi", "internet", "adapters"]),
        new("Drivers", typeof(DriversPage), SymbolRegular.DeveloperBoard24, ["driver updates"]),
        new("App updates", typeof(AppUpdatesPage), SymbolRegular.ArrowCircleUp24, ["update apps", "winget", "outdated apps"]),
        new("Battery", typeof(BatteryPage), SymbolRegular.Battery1024, ["charge"]),
        new("Settings", typeof(SettingsPage), SymbolRegular.Settings24, ["preferences", "options", "hotkey", "alerts"]),
    ];

    private readonly IServiceProvider _services;
    private readonly IHardwareMonitorService _monitor;
    private readonly IProcessService _processes;
    private readonly IAppIndex _apps;
    private readonly CpuUsageTracker _cpu = new();
    private readonly Dictionary<string, string?> _descriptions = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<(int, long), double> _cpuNow = [];
    private IReadOnlyList<ProcessSample> _samples = [];
    private SystemSnapshot? _system;
    private IReadOnlyList<NetAdapter> _adapters = [];
    private bool? _internet;
    private WifiStatus? _wifi;
    private IReadOnlyList<BatteryInfo> _batteries = [];
    private IReadOnlyList<ServiceInfo>? _serviceList;
    private readonly WebAnswerClient _web = new();
    private CancellationTokenSource? _webCts;
    private string? _webPending;
    private (string Query, WebResult Result)? _webLast;
    private readonly PcWorkbench.Core.Network.PublicIp _publicIp = new();
    /// <summary>The public address lookup: running, or finished without an answer (offline).</summary>
    private bool _publicIpLooking, _publicIpFailed;
    private sealed class AskState
    {
        public required string Question;
        public string Answer = "";
        public bool Done;
        public string? Error;
        public CancellationTokenSource Cts = new();
    }
    private AskState? _askState;
    /// <summary>The short answer written on this PC for a web search: (search, text or null = none, done).</summary>
    private (string Search, string? Text, bool Done, CancellationTokenSource Cts)? _webAi;

    public CommandBarViewModel(IServiceProvider services)
    {
        _services = services;
        _monitor = services.GetRequiredService<IHardwareMonitorService>();
        _processes = services.GetRequiredService<IProcessService>();
        _apps = services.GetRequiredService<IAppIndex>();
    }

    public ObservableCollection<CommandItem> Results { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private CommandItem? _selected;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isWorking;

    public event EventHandler? CloseRequested;

    partial void OnQueryChanged(string value)
    {
        Status = null;
        Rebuild();
    }

    // ---------------------------------------------------------------- lifecycle

    /// <summary>Called each time the bar opens: refresh the facts that answers are built from, in the background.</summary>
    public void Opened()
    {
        _monitor.Acquire();
        _apps.RefreshInBackground();
        SampleProcesses();
        _ = Task.Run(() =>
        {
            var system = Safe(() => _services.GetRequiredService<ISystemInfoService>().GetSnapshot());
            var net = _services.GetRequiredService<INetworkService>();
            var adapters = Safe(net.GetAdapters) ?? [];
            var internet = Safe(() => net.IsConnectedToInternet());
            var wifi = Safe(() => _services.GetRequiredService<IWifiService>().GetStatus(scan: false));
            var batteries = Safe(() => _services.GetRequiredService<IBatteryService>().GetBatteries()) ?? [];
            _ = _services.GetRequiredService<PcWorkbench.App.Services.CrashService>().RefreshAsync();
            Application.Current.Dispatcher.Invoke(() =>
            {
                _system = system;
                _adapters = adapters;
                _internet = internet;
                _wifi = wifi;
                _batteries = batteries;
                SampleProcesses(); // second sample, so CPU % is meaningful
                Rebuild(keepSelection: true);
            });
        });
        Rebuild();
    }

    public void Closed()
    {
        _monitor.Release();
        _serviceList = null;
        _webCts?.Cancel();
        _webPending = null;
        _publicIpFailed = false;
        Query = "";
        Status = null;
    }

    /// <summary>Called about once a second while open: keeps answers (temps, CPU…) live.</summary>
    public void Tick()
    {
        SampleProcesses();
        if (Results.Any(r => r.Kind is "Info" or "CPU" or "RAM")) Rebuild(keepSelection: true);
    }

    private static T? Safe<T>(Func<T> f)
    {
        try { return f(); }
        catch (Exception) { return default; }
    }

    private void SampleProcesses()
    {
        _samples = _processes.Sample();
        _cpuNow = _cpu.Update(_samples, DateTime.UtcNow.Ticks, Environment.ProcessorCount);
    }

    // ---------------------------------------------------------------- running

    public async Task RunSelectedAsync()
    {
        var item = Selected ?? Results.FirstOrDefault();
        if (item is null || IsWorking) return;
        if (item.ConfirmText is not null && !item.Armed)
        {
            foreach (var r in Results) r.Armed = false;
            item.Armed = true;
            Status = "Press Enter again to confirm, or Esc to cancel.";
            return;
        }
        IsWorking = true;
        try
        {
            var result = await item.Run();
            Status = result.Message;
            if (result.Close) CloseRequested?.Invoke(this, EventArgs.Empty);
            else Rebuild(keepSelection: true);
        }
        catch (Exception e)
        {
            Status = "Couldn't do that: " + e.Message;
        }
        finally
        {
            IsWorking = false;
        }
    }

    public void Move(int delta)
    {
        if (Results.Count == 0) return;
        foreach (var r in Results) r.Armed = false;
        int i = Selected is null ? -1 : Results.IndexOf(Selected);
        Selected = Results[((i + delta) % Results.Count + Results.Count) % Results.Count];
    }

    // ---------------------------------------------------------------- building results

    private void Rebuild(bool keepSelection = false)
    {
        string? selectedTitle = keepSelection ? Selected?.Title : null;
        bool wasArmed = keepSelection && Selected?.Armed == true;
        var items = Build(Query.Trim());
        Results.Clear();
        foreach (var i in items.OrderByDescending(i => i.Score).Take(MaxResults)) Results.Add(i);
        Selected = Results.FirstOrDefault(r => r.Title == selectedTitle) ?? Results.FirstOrDefault();
        if (wasArmed && Selected is not null && Selected.Title == selectedTitle) Selected.Armed = true;
    }

    private List<CommandItem> Build(string text)
    {
        var list = new List<CommandItem>();
        if (text.Length == 0)
        {
            list.AddRange(Suggestions());
            return list;
        }

        // Only text marked as a search ("? …", "search …", "wiki …") is ever sent online.
        if (WebSearch.Parse(text) is { } search)
        {
            list.AddRange(WebItems(search));
            return list;
        }
        if (WebSearch.IsBarePrefix(text))
        {
            list.Add(new CommandItem
            {
                Title = "Type what to look up", Subtitle = "e.g. \"? how tall is the eiffel tower\" or \"search cheap ssd 2tb\"",
                Icon = SymbolRegular.Globe24, Kind = "Web", Score = 3000,
                Run = () => Task.FromResult(new CommandResult(null, false)),
            });
            if (text == "?") return list;
        }

        if (AskRouter.LooksLikeQuestion(text)) list.Add(AskItem(text));

        if (Calculator.LooksLikeMath(text) && Calculator.Evaluate(text) is { } value)
        {
            string shown = Calculator.Format(value);
            list.Add(new CommandItem
            {
                Title = "= " + shown, Subtitle = "Enter copies the result", Icon = SymbolRegular.Calculator24, Kind = "Calc", Score = 2000,
                Run = () => { Clipboard.SetText(shown.Replace(",", "")); return Task.FromResult(CommandResult.Say($"Copied {shown}")); },
            });
            return list;
        }

        var q = CommandQuery.Parse(text);
        switch (q.Verb)
        {
            case Verb.Kill:
                list.AddRange(KillItems(q.Argument));
                return list;
            case Verb.Unlock:
                list.AddRange(PathItems(q.Argument, onlyUnlock: true));
                return list;
            case Verb.Disk:
                list.AddRange(PathItems(q.Argument, onlyDisk: true));
                return list;
            case Verb.StartService or Verb.StopService or Verb.RestartService:
                list.AddRange(ServiceItems(q.Verb, q.Argument));
                if (q.Verb is Verb.StartService) list.AddRange(AppItems(q.Argument)); // "start steam" means the app
                return list;
            case Verb.Uninstall:
                list.Add(UninstallItem(q.Argument));
                return list;
            case Verb.Open:
                list.AddRange(PageItems(q.Argument));
                list.AddRange(AppItems(q.Argument));
                return list;
        }

        list.AddRange(PathItems(text));
        list.AddRange(TimelineItems(text));
        list.AddRange(AnswerItems(text));
        list.AddRange(MouseProfileItems(text));
        list.AddRange(ActionItems(text));
        list.AddRange(PageItems(text));
        list.AddRange(AppItems(text));
        list.AddRange(HogItems(text));
        return list;
    }

    private IEnumerable<CommandItem> Suggestions()
    {
        int s = 100;
        foreach (var i in AnswerItems("temps").Take(1)) { i.Score = s--; yield return i; }
        foreach (var i in AnswerItems("memory").Take(1)) { i.Score = s--; yield return i; }
        string[] examples =
        [
            "what's using cpu  ·  memory hogs",
            "kill chrome  ·  stop service spooler  ·  open steam",
            "flush dns  ·  empty recycle bin  ·  lock",
            "12*37  ·  my ip  ·  disk space  ·  D:\\file.zip",
            "? eiffel tower  ·  search cheap ssd 2tb",
        ];
        foreach (var e in examples)
        {
            string example = e;
            yield return new CommandItem
            {
                Title = example, Subtitle = "Try typing", Icon = SymbolRegular.Lightbulb24, Score = s--,
                Run = () =>
                {
                    Query = example.Split("  ·  ")[0];
                    return Task.FromResult(new CommandResult(null, false));
                },
            };
        }
    }

    // ---- web answers

    private IEnumerable<CommandItem> WebItems(string search)
    {
        var result = _web.Cached(search) ?? (_webLast is { } last && last.Query.Equals(search, StringComparison.OrdinalIgnoreCase) ? last.Result : null);
        string quoted = $"\u201C{search}\u201D";
        int s = 3000;
        if (result is null)
        {
            StartLookup(search);
            yield return new CommandItem
            {
                Title = $"Looking up {quoted}\u2026", Subtitle = "Asking DuckDuckGo · Enter opens Google",
                Icon = SymbolRegular.Globe24, Kind = "Web", Score = s--, Run = () => OpenUrl(WebSearch.GoogleUrl(search)),
            };
        }
        else if (WebAiItem(search, result) is { } ai)
        {
            ai.Score = s--;
            yield return ai;
        }
        if (result is not null && result.Answer is { } a)
        {
            yield return new CommandItem
            {
                Title = a.Title, Subtitle = WebSearch.Shorten(a.Text), Wrap = true, Icon = SymbolRegular.BookInformation24,
                Kind = a.Source, Score = s--, Run = () => OpenUrl(WebSearch.GoogleUrl(search)),
            };
        }
        else if (result is not null && result.Links.Count == 0)
        {
            yield return new CommandItem
            {
                Title = $"No quick answer for {quoted}", Subtitle = "Enter opens the full results on Google",
                Icon = SymbolRegular.Globe24, Kind = "Web", Score = s--, Run = () => OpenUrl(WebSearch.GoogleUrl(search)),
            };
        }
        foreach (var l in result?.Links ?? [])
        {
            string url = l.Url;
            yield return new CommandItem
            {
                Title = l.Title, Subtitle = l.Snippet, Icon = SymbolRegular.Link24, Kind = l.Source, Score = s--, Run = () => OpenUrl(url),
            };
        }
        yield return new CommandItem
        {
            Title = $"Search Google for {quoted}", Subtitle = "Opens in your browser", Icon = SymbolRegular.Search24, Kind = "Web",
            Score = s--, Run = () => OpenUrl(WebSearch.GoogleUrl(search)),
        };
        yield return new CommandItem
        {
            Title = $"Search DuckDuckGo for {quoted}", Subtitle = "Opens in your browser", Icon = SymbolRegular.Search24, Kind = "Web",
            Score = s--, Run = () => OpenUrl(WebSearch.DuckDuckGoUrl(search)),
        };
    }

    /// <summary>The "short answer" row: written on this PC from the results, when Ask your PC is set up.</summary>
    private CommandItem? WebAiItem(string search, WebResult result)
    {
        var ask = _services.GetRequiredService<AskService>();
        if (!ask.WebAnswersOn || (result.Answer is null && result.Links.Count == 0)) return null;
        if (_webAi is not { } w || !w.Search.Equals(search, StringComparison.OrdinalIgnoreCase))
        {
            StartWebAi(search, result, ask);
            w = _webAi!.Value;
        }
        if (w.Done && w.Text is null) return null;
        return new CommandItem
        {
            Title = w.Done ? "Short answer, written on this PC from the results below" : "Writing a short answer on this PC\u2026",
            Subtitle = w.Done ? w.Text : "From the results below", Tall = w.Done, Icon = SymbolRegular.BrainCircuit24, Kind = "AI",
            Run = () => OpenUrl(WebSearch.GoogleUrl(search)),
        };
    }

    private void StartWebAi(string search, WebResult result, AskService ask)
    {
        _webAi?.Cts.Cancel();
        var cts = new CancellationTokenSource();
        _webAi = (search, null, false, cts);
        _ = Task.Run(async () =>
        {
            string? text = null;
            try { text = await ask.WebAnswerAsync(search, result, cts.Token); }
            catch (OperationCanceledException) { return; }
            catch (Exception) { }
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (cts.IsCancellationRequested || _webAi?.Cts != cts) return;
                _webAi = (search, text, true, cts);
                if (string.Equals(WebSearch.Parse(Query.Trim()), search, StringComparison.OrdinalIgnoreCase)) Rebuild(keepSelection: true);
            });
        });
    }

    /// <summary>Looks the search up after a short pause in typing, then refreshes the list if it's still what's typed.</summary>
    private void StartLookup(string search)
    {
        if (string.Equals(_webPending, search, StringComparison.OrdinalIgnoreCase)) return;
        _webCts?.Cancel();
        var cts = _webCts = new CancellationTokenSource();
        _webPending = search;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, cts.Token);
                var result = await _web.LookupAsync(search, cts.Token);
                Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    _webLast = (search, result);
                    _webPending = null;
                    if (string.Equals(WebSearch.Parse(Query.Trim()), search, StringComparison.OrdinalIgnoreCase)) Rebuild(keepSelection: true);
                });
            }
            catch (OperationCanceledException) { }
        });
    }

    // ---------------------------------------------------------------- Ask your PC

    private CommandItem AskItem(string question)
    {
        var ask = _services.GetRequiredService<AskService>();
        if (!ask.IsReady)
            return new CommandItem
            {
                Title = "Ask your PC", Subtitle = "Answers questions like this one, privately on this PC. Enter to set it up (one download)",
                Icon = SymbolRegular.BrainCircuit24, Kind = "AI", Score = 1500,
                Run = () => { Open(typeof(AskPage)); return Task.FromResult(CommandResult.Done); },
            };
        var state = _askState is { } st && st.Question.Equals(question, StringComparison.OrdinalIgnoreCase) ? st : null;
        if (state is null)
            return new CommandItem
            {
                Title = "Ask your PC", Subtitle = "Enter to answer from PcWorkbench's records, on this PC (nothing is sent online)",
                Icon = SymbolRegular.BrainCircuit24, Kind = "AI", Score = 2500,
                Run = () => { StartAsk(question); return Task.FromResult(new CommandResult(null, false)); },
            };
        string shown = state.Error ?? (state.Answer.Length > 0 ? state.Answer : "Thinking on this PC…");
        return new CommandItem
        {
            Title = state.Done ? "Ask your PC" : "Ask your PC: answering…", Subtitle = shown, Tall = true,
            Icon = SymbolRegular.BrainCircuit24, Kind = "AI", Score = 2500,
            Run = () =>
            {
                // Enter on a finished answer opens the page with the details (what the answer was based on).
                if (!state.Done) return Task.FromResult(new CommandResult(null, false));
                _services.GetRequiredService<AskViewModel>().AskFromElsewhere(question);
                Open(typeof(AskPage));
                return Task.FromResult(CommandResult.Done);
            },
        };
    }

    private void StartAsk(string question)
    {
        _askState?.Cts.Cancel();
        var state = _askState = new AskState { Question = question };
        var ask = _services.GetRequiredService<AskService>();
        var dispatcher = Application.Current.Dispatcher;
        void Update() => dispatcher.BeginInvoke(() =>
        {
            if (_askState == state && AskRouter.LooksLikeQuestion(Query.Trim()) && Query.Trim().Equals(question, StringComparison.OrdinalIgnoreCase))
                Rebuild(keepSelection: true);
        });
        Rebuild(keepSelection: true);
        _ = Task.Run(async () =>
        {
            try
            {
                var facts = await ask.GatherAsync(question, state.Cts.Token);
                var sb = new System.Text.StringBuilder();
                var last = DateTime.MinValue;
                await foreach (var piece in ask.AnswerAsync(question, facts, state.Cts.Token))
                {
                    sb.Append(piece);
                    state.Answer = AskPrompt.Clean(sb.ToString());
                    if (DateTime.Now - last > TimeSpan.FromMilliseconds(120)) { last = DateTime.Now; Update(); }
                }
                if (state.Answer.Length == 0) state.Answer = "No answer came back. Try asking in other words.";
                state.Answer += "   (Enter: open with details)";
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                state.Error = "Couldn't answer: " + e.Message;
            }
            state.Done = true;
            Update();
        });
    }

    private static Task<CommandResult> OpenUrl(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.FromResult(CommandResult.Done);
    }

    // ---- pages

    private IEnumerable<CommandItem> PageItems(string text)
    {
        foreach (var p in Pages)
        {
            if (p.Page == typeof(BatteryPage) && _system?.HasBattery == false) continue;
            int score = Fuzzy.Best(text, p.Name, p.Aliases);
            if (score <= 0) continue;
            yield return new CommandItem
            {
                Title = p.Name, Subtitle = "Open in PcWorkbench", Icon = p.Icon, Kind = "Page", Score = score - 20,
                Run = () => { Open(p.Page); return Task.FromResult(CommandResult.Done); },
            };
        }
    }

    private static void Open(Type page) => ((App)Application.Current).ShowMainWindow(page);

    // ---- apps

    private IEnumerable<CommandItem> AppItems(string text) =>
        _apps.Apps
            .Select(a => (App: a, Score: Fuzzy.Score(text, a.Name)))
            .Where(x => x.Score >= 300)
            .OrderByDescending(x => x.Score)
            .Take(5)
            .Select(x => new CommandItem
            {
                Title = x.App.Name, Subtitle = "Launch", Icon = SymbolRegular.Open24, Kind = "App", Score = x.Score - 30,
                Run = () => { _apps.Launch(x.App); return Task.FromResult(CommandResult.Done); },
            });

    // ---- answers

    private sealed record Answer(string Name, string[] Aliases, Func<IEnumerable<CommandItem>> Make);

    private IEnumerable<CommandItem> AnswerItems(string text)
    {
        Answer[] answers =
        [
            new("Temperatures", ["temps", "temp", "heat", "hot", "cpu temp", "gpu temp"], Temps),
            new("CPU", ["cpu load", "processor"], Cpu),
            new("GPU", ["gpu load", "graphics"], Gpu),
            new("Memory", ["ram", "memory usage"], Memory),
            new("Disk space", ["space", "free space", "drives", "storage", "disk"], Disks),
            new("Uptime", ["how long on", "since restart"], Uptime),
            new("This week", ["my week", "week summary", "weekly summary", "this week", "last week", "how was my week", "how was my pc this week"], WeekAnswer),
            new("Start-up time", ["boot time", "slow start", "slow to start", "startup time", "slow boot", "why is my pc slow to start", "how long to start"], BootAnswer),
            new("IP address", ["ip", "my ip", "local ip", "public ip", "external ip", "ip address"], Ip),
            new("Internet", ["online", "connection", "am i online", "network status"], Internet),
            new("Wi-Fi", ["wifi", "wireless", "signal", "ssid"], WifiAnswer),
            new("Battery", ["charge", "power"], BatteryAnswer),
            new("What changed", ["sentinel", "changes", "anything new", "new startup"], SentinelAnswer),
            new("Cooling health", ["dust", "cooling", "thermal paste", "fans dirty", "overheating"], CoolingAnswer),
            new("Mic and camera", ["who used my mic", "who used my camera", "mic", "camera", "webcam", "location used"], PrivacyAnswer),
            new("Last game", ["last game", "how did my game run", "game report", "my fps", "was it throttling"], GameAnswer),
            new("Electricity cost", ["how much power", "power usage", "electricity", "energy use", "what does my pc cost", "kwh", "watts now"], PowerAnswer),
            new("Who's using the internet", ["what's using my internet", "whats using my internet", "who is using my internet", "using my internet", "who's my pc talking to", "using data", "bandwidth"], ConnectionsAnswer),
            new("Why did my PC crash", ["crash", "crashes", "crashed", "blue screen", "bsod", "why did it restart", "stability"], CrashAnswer),
        ];
        foreach (var a in answers)
        {
            int score = Fuzzy.Best(text, a.Name, a.Aliases);
            if (score <= 0) continue;
            int i = 0;
            foreach (var item in a.Make())
            {
                item.Score = score + 10 - i++;   // answers rank just above the page of the same name
                yield return item;
            }
        }
    }

    private IEnumerable<CommandItem> WeekAnswer()
    {
        var thisWeek = PcWorkbench.Core.Weekly.WeeklySummary.WeekStart(DateTime.Now);
        var monday = Query.Contains("last week", StringComparison.OrdinalIgnoreCase) ? thisWeek.AddDays(-7)
            : Query.Contains("this week", StringComparison.OrdinalIgnoreCase) ? thisWeek
            : PcWorkbench.Core.Weekly.WeeklySummary.DefaultWeek(DateTime.Now);
        var r = _services.GetRequiredService<WeeklyService>().Build(monday);
        var head = Info(r.Headline, (monday == thisWeek ? "This week" : "Last week") + $" · {r.Range} · opens the Dashboard",
            r.ProblemCount > 0 ? SymbolRegular.Warning24 : SymbolRegular.CalendarCheckmark24, typeof(DashboardPage));
        yield return new CommandItem { Title = head.Title, Subtitle = head.Subtitle, Icon = head.Icon, Kind = head.Kind, Wrap = true,
            Run = async () =>
            {
                Open(typeof(DashboardPage));
                await _services.GetRequiredService<DashboardViewModel>().LoadWeekAsync(monday);
                return CommandResult.Done;
            } };
        foreach (var l in r.Lines.OrderByDescending(l => l.IsProblem).Take(6))
        {
            var item = Info(l.Text, null, l.IsProblem ? SymbolRegular.Warning24 : SymbolRegular.Info24,
                l.Page is { } p ? Views.MainWindow.PageType(p) : null);
            yield return new CommandItem { Title = item.Title, Subtitle = item.Subtitle, Icon = item.Icon, Kind = item.Kind, Run = item.Run, Wrap = true };
        }
    }

    private IEnumerable<CommandItem> BootAnswer()
    {
        if (!BootService.CanRead)
        {
            yield return Info("Start-up time needs administrator", "Windows only lets administrator programs read how long each start took",
                SymbolRegular.Timer24, typeof(StartupPage));
            yield break;
        }
        var h = _services.GetRequiredService<BootService>().Get();
        string? trend = BootAnalysis.Trend(h, DateTime.Now);
        var top = BootAnalysis.TopCulprits(h, DateTime.Now.AddDays(-30), 1).FirstOrDefault();
        string sub = string.Join("  ·  ", new[] { trend, top is null ? null : $"Most often slowed by {top.Friendly} (+{BootAnalysis.Duration(top.AverageDelayMs)})" }
            .Where(x => x is not null));
        var item = Info(BootAnalysis.Headline(h, DateTime.Now), sub.Length > 0 ? sub : "Opens Startup apps", SymbolRegular.Timer24, typeof(StartupPage));
        yield return new CommandItem { Title = item.Title, Subtitle = item.Subtitle, Icon = item.Icon, Kind = item.Kind, Run = item.Run, Wrap = true };
    }

    private static CommandItem Info(string title, string? subtitle, SymbolRegular icon, Type? page, string? copy = null) => new()
    {
        Title = title, Subtitle = subtitle, Icon = icon, Kind = "Info",
        Run = () =>
        {
            if (copy is not null)
            {
                Clipboard.SetText(copy);
                return Task.FromResult(CommandResult.Say($"Copied {copy}"));
            }
            if (page is null) return Task.FromResult(new CommandResult(null, false));
            Open(page);
            return Task.FromResult(CommandResult.Done);
        },
    };

    private static string Deg(float? v) => v is { } t ? $"{t:0} °C" : "n/a";
    private static string Pct(float? v) => v is { } t ? $"{t:0}%" : "n/a";

    private IEnumerable<CommandItem> Temps()
    {
        if (_monitor.Latest.Timestamp == DateTime.MinValue)
        {
            yield return Info("Reading sensors…", "The first reading takes a few seconds", SymbolRegular.Temperature24, typeof(MonitorPage));
            yield break;
        }
        var h = _monitor.Latest.Headline;
        string note = h.CpuTemp is null && !Elevation.IsElevated ? "  ·  CPU temperature needs administrator rights" : "";
        yield return Info($"CPU {Deg(h.CpuTemp)}  ·  GPU {Deg(h.GpuTemp)}", $"Load: CPU {Pct(h.CpuLoad)}, GPU {Pct(h.GpuLoad)}{note}",
            SymbolRegular.Temperature24, typeof(MonitorPage));
    }

    private IEnumerable<CommandItem> Cpu()
    {
        var h = _monitor.Latest.Headline;
        yield return Info($"CPU load {Pct(h.CpuLoad)}  ·  {Deg(h.CpuTemp)}", _system?.CpuName, SymbolRegular.DeveloperBoard24, typeof(MonitorPage));
    }

    private IEnumerable<CommandItem> Gpu()
    {
        var h = _monitor.Latest.Headline;
        yield return Info($"GPU load {Pct(h.GpuLoad)}  ·  {Deg(h.GpuTemp)}", _system?.Gpus.FirstOrDefault(), SymbolRegular.Video24, typeof(MonitorPage));
    }

    private IEnumerable<CommandItem> Memory()
    {
        if (_system is null) yield break;
        var s = Safe(() => _services.GetRequiredService<ISystemInfoService>().Refresh(_system)) ?? _system;
        long used = s.TotalMemoryBytes - s.AvailableMemoryBytes;
        var top = _samples.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Bytes: g.Sum(p => p.PrivateWorkingSet)))
            .OrderByDescending(x => x.Bytes).Take(3)
            .Select(x => $"{Path.GetFileNameWithoutExtension(x.Name)} {ByteSize.Format(x.Bytes)}");
        yield return Info($"Memory {ByteSize.Format(used)} of {ByteSize.Format(s.TotalMemoryBytes)} used ({used * 100.0 / s.TotalMemoryBytes:0}%)",
            "Biggest: " + string.Join(", ", top), SymbolRegular.Ram20, typeof(ProcessesPage));
    }

    private IEnumerable<CommandItem> Disks()
    {
        if (_system is null) yield break;
        foreach (var d in _system.Drives)
            yield return Info($"{d.Name.TrimEnd('\\')}  {ByteSize.Format(d.FreeBytes)} free of {ByteSize.Format(d.TotalBytes)}",
                (string.IsNullOrWhiteSpace(d.Label) ? "" : d.Label + " · ") + $"{d.UsedPercent:0}% used · Enter shows what's using it",
                SymbolRegular.Storage24, typeof(DiskUsagePage));
    }

    private static IEnumerable<CommandItem> Uptime()
    {
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string text = up.TotalDays >= 1 ? $"{(int)up.TotalDays} d {up.Hours} h" : $"{up.Hours} h {up.Minutes} min";
        yield return Info($"Up for {text}", $"Since {DateTime.Now - up:ddd d MMM, HH:mm}", SymbolRegular.Clock24, null);
    }

    private NetAdapter? ActiveAdapter => _adapters.FirstOrDefault(a => a.IsUp && !a.IsVirtual && a.Gateways.Count > 0);

    private IEnumerable<CommandItem> Ip()
    {
        if (ActiveAdapter is { } a)
        {
            string ip = a.IPv4.FirstOrDefault() ?? a.IPv6.FirstOrDefault() ?? "?";
            yield return Info($"Local IP {ip}", $"This PC on your home network · {a.Name} · router {a.Gateways.FirstOrDefault(g => g.Contains('.'))} · Enter copies it",
                SymbolRegular.Home24, null, copy: ip);
        }
        if (_publicIp.Cached is { } pub)
        {
            yield return Info($"Public IP {pub}", "What websites see for your whole home connection · Enter copies it", SymbolRegular.Globe24, null, copy: pub);
            yield break;
        }
        // Looked up by itself only for a plain "my ip" / "public ip"; anything vaguer waits for Enter, so nothing goes online by accident.
        if (PcWorkbench.Core.Network.PublicIp.IsAskingFor(Query) && !_publicIpFailed) LookUpPublicIp();
        yield return new CommandItem
        {
            Title = _publicIpLooking ? "Public IP: looking it up…" : _publicIpFailed ? "Public IP: couldn't look it up (offline?)" : "Public IP: Enter to look it up",
            Subtitle = "The address websites see for your home connection · asks api.ipify.org, only when you want it",
            Icon = SymbolRegular.Globe24, Kind = "Info",
            Run = () =>
            {
                _publicIpFailed = false;
                LookUpPublicIp();
                return Task.FromResult(new CommandResult("Looking up your public IP…", false));
            },
        };
    }

    private void LookUpPublicIp()
    {
        if (_publicIpLooking) return;
        _publicIpLooking = true;
        _ = Task.Run(async () =>
        {
            string? ip = await _publicIp.GetAsync();
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _publicIpLooking = false;
                _publicIpFailed = ip is null;
                Rebuild(keepSelection: true);
            });
        });
    }

    private IEnumerable<CommandItem> Internet()
    {
        var a = ActiveAdapter;
        string title = a is null ? "Not connected" : _internet switch { true => "Online", false => "Connected, but no internet", _ => "Connected" };
        yield return Info(title, a is null ? null : $"via {a.Kind} ({a.Name})", SymbolRegular.Globe24, typeof(NetworkPage));
    }

    private IEnumerable<CommandItem> WifiAnswer()
    {
        if (_wifi is not { HasAdapter: true } w) yield break;
        yield return w.Connection is { } c
            ? Info($"Wi-Fi: {c.Ssid}  ·  {c.SignalPercent}%", string.Join(" · ", new[] { c.Band, c.Standard, c.Security }.Where(x => x is not null)),
                SymbolRegular.Wifi124, typeof(NetworkPage))
            : Info($"Wi-Fi: {w.State}", w.Problem, SymbolRegular.WifiOff24, typeof(NetworkPage));
    }

    /// <summary>"what happened at 3pm", "why was it slow at 15:20", "yesterday 9am": the busiest programs around then.</summary>
    private IEnumerable<CommandItem> TimelineItems(string text)
    {
        if (TimelineAnalysis.ParseTime(text, DateTime.Now) is not { } t) yield break;
        var day = _services.GetRequiredService<TimelineStore>().ReadDay(t.Date);
        var around = TimelineAnalysis.Around(day, t, TimeSpan.FromMinutes(5));
        string when = t.Date == DateTime.Today ? $"{t:HH:mm}" : t.Date == DateTime.Today.AddDays(-1) ? $"yesterday {t:HH:mm}" : $"{t:ddd d MMM HH:mm}";
        string title, sub;
        if (around.Count == 0)
        {
            title = $"Nothing recorded around {when}";
            sub = "PcWorkbench wasn't running, or the PC was off or asleep. Enter opens the timeline.";
        }
        else
        {
            var culprits = TimelineAnalysis.Culprits(around, 3);
            float? cpu = around.Max(s => s.CpuLoad), temp = around.Max(s => s.CpuTemp);
            title = culprits.Count == 0
                ? $"Around {when}: nothing was very busy"
                : $"Around {when}: " + string.Join(", ", culprits.Select(c => $"{TimelineAnalysis.Friendly(c.Name)} {c.Cpu:0}%"));
            sub = $"CPU up to {cpu:0}%" + (temp is { } tt ? $", {tt:0} °C" : "") + " · Enter opens the timeline at that minute";
        }
        yield return new CommandItem
        {
            Title = title, Subtitle = sub, Icon = SymbolRegular.History24, Kind = "Info", Score = 1500,
            Run = () =>
            {
                Open(typeof(TimelinePage));
                _services.GetRequiredService<TimelineViewModel>().Activate(t);
                return Task.FromResult(CommandResult.Done);
            },
        };
    }

    private IEnumerable<CommandItem> SentinelAnswer()
    {
        var engine = _services.GetRequiredService<SentinelEngine>();
        var fresh = engine.Changes.Where(c => !c.Acknowledged).ToList();
        string title = fresh.Count switch
        {
            0 => "Sentinel: nothing new",
            1 => $"Sentinel: {fresh[0].Title.ToLowerInvariant()}: {fresh[0].Name}",
            _ => $"Sentinel: {fresh.Count} new changes",
        };
        string? sub = fresh.Count > 1 ? string.Join(", ", fresh.Take(3).Select(c => c.Name)) + (fresh.Count > 3 ? "…" : "")
            : engine.LastCheck is { } t ? $"Last checked {t:HH:mm}" : "Not checked yet";
        yield return Info(title, sub, SymbolRegular.ShieldCheckmark24, typeof(SentinelPage));
    }

    private IEnumerable<CommandItem> CoolingAnswer()
    {
        var verdicts = _services.GetRequiredService<PcWorkbench.App.Services.CoolingWatcher>().Verdicts;
        if (verdicts.Count == 0)
        {
            yield return Info("Cooling health: open the Hardware monitor to check", null, SymbolRegular.Temperature24, typeof(MonitorPage));
            yield break;
        }
        foreach (var v in verdicts)
            yield return Info($"{(v.Device == "CPU" ? "CPU" : "GPU")} cooling: {v.Title}", v.Text, SymbolRegular.Temperature24, typeof(MonitorPage));
    }

    private IEnumerable<CommandItem> PrivacyAnswer()
    {
        var uses = PcWorkbench.Core.Privacy.PrivacyRadar.Read();
        var now = DateTime.Now;
        foreach (var cap in PcWorkbench.Core.Privacy.PrivacyRadar.All.Take(2)) // microphone, camera
        {
            var live = uses.Where(u => u.Capability == cap && u.InUse).ToList();
            var last = uses.FirstOrDefault(u => u.Capability == cap);
            string title = live.Count > 0 ? $"{Cap(cap.Name)} in use by {string.Join(", ", live.Select(u => u.AppName))}"
                : last is not null ? $"{Cap(cap.Name)} last used by {last.AppName}" : $"{Cap(cap.Name)}: never used";
            string? sub = live.Count == 0 && last is not null ? PcWorkbench.Core.Privacy.PrivacyRadar.When(last, now) : null;
            yield return Info(title, sub, cap.Id == "webcam" ? SymbolRegular.Camera24 : SymbolRegular.Mic24, typeof(PrivacyPage));
        }

        static string Cap(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    }

    private IEnumerable<CommandItem> GameAnswer()
    {
        var games = _services.GetRequiredService<PcWorkbench.App.Services.GameWatcher>();
        if (games.NowPlaying is { } now)
            yield return Info($"Recording {now} now", "The report appears when the game closes", SymbolRegular.Games24, typeof(GamesPage));
        var last = games.Store.All.FirstOrDefault();
        if (last is null)
        {
            if (games.NowPlaying is null)
                yield return Info("No game sessions recorded yet", "Play something; PcWorkbench records it in the background", SymbolRegular.Games24, typeof(GamesPage));
            yield break;
        }
        yield return Info($"{last.Name}: {PcWorkbench.Core.Games.GameReportBuilder.Headline(last)}", games.Trend(last) is { Lines.Count: > 0 } trend ? trend.Text : last.Findings.FirstOrDefault(), SymbolRegular.Games24, typeof(GamesPage));
    }

    private IEnumerable<CommandItem> PowerAnswer()
    {
        var energy = _services.GetRequiredService<PcWorkbench.App.Services.EnergyRecorder>();
        var today = DateTime.Now;
        var days = energy.Store.Days(new DateTime(today.Year, today.Month, 1).AddMonths(-1));
        string headline = PcWorkbench.Core.Energy.EnergySummary.Headline(days, today, energy.Price, energy.Currency);
        var now = energy.NowWatts(_services.GetRequiredService<PcWorkbench.Core.Hardware.IHardwareMonitorService>().Latest);
        yield return Info(now is { } w ? $"Using about {w:0} W right now" : "Power and electricity cost", headline, SymbolRegular.Flash24, typeof(PowerPage));
        if (energy.Price is not > 0)
            yield return Info("Enter your electricity price to see costs", "On the Power and cost page", SymbolRegular.Flash24, typeof(PowerPage));
    }

    private IEnumerable<CommandItem> ConnectionsAnswer()
    {
        var service = _services.GetRequiredService<PcWorkbench.App.Services.ConnectionService>();
        var apps = service.ReadRecent().Where(a => a.Places.Any(p => !p.IsLocal)).ToList();
        if (apps.Count == 0)
        {
            yield return Info("Nothing is talking to the internet right now", null, SymbolRegular.Globe24, typeof(ConnectionsPage));
            yield break;
        }
        bool counting = service.IsCounting;
        yield return Info($"{apps.Count} app{(apps.Count == 1 ? " is" : "s are")} online right now",
            counting ? "Busiest first, counted since you opened the Connections page" : "Most connections first. Run as administrator to see data amounts",
            SymbolRegular.Globe24, typeof(ConnectionsPage));
        foreach (var a in apps.Take(3))
        {
            var places = a.Places.Where(p => !p.IsLocal).Take(3).Select(p => p.Domain ?? p.Display);
            string amount = counting ? $"↑ {PcWorkbench.Core.Common.ByteSize.Format(a.Sent)} ↓ {PcWorkbench.Core.Common.ByteSize.Format(a.Received)}  ·  "
                : $"{a.Connections} connection{(a.Connections == 1 ? "" : "s")}  ·  ";
            yield return Info(PcWorkbench.Core.Privacy.PrivacyRadar.TidyExeName(System.IO.Path.GetFileNameWithoutExtension(a.Name)),
                amount + string.Join(", ", places), SymbolRegular.Globe24, typeof(ConnectionsPage));
        }
    }

    private IEnumerable<CommandItem> CrashAnswer()
    {
        var crashes = _services.GetRequiredService<PcWorkbench.App.Services.CrashService>();
        if (!crashes.HasData)
        {
            yield return Info("Crashes: reading Windows' crash records…", "Open the Crashes page for the full story", SymbolRegular.ErrorCircle24, typeof(CrashesPage));
            yield break;
        }
        var week = crashes.Since(DateTime.Now.AddDays(-7));
        var summary = PcWorkbench.Core.Crashes.CrashExplainer.Summarize(week, "this week", crashes.GraphicsDriver);
        var groups = PcWorkbench.Core.Crashes.CrashExplainer.Group(week, crashes.GraphicsDriver);
        yield return Info(summary.Headline.TrimEnd('.'), groups.Count == 0 && crashes.Stability is { } s ? $"Stability {s.Now:0.#}/10 ({s.Label})" : groups.FirstOrDefault()?.Advice,
            SymbolRegular.ErrorCircle24, typeof(CrashesPage));
        foreach (var g in groups.Take(2))
            yield return Info(g.Title, g.Detail, SymbolRegular.ErrorCircle24, typeof(CrashesPage));
    }

    private IEnumerable<CommandItem> BatteryAnswer()
    {
        foreach (var b in _batteries)
            yield return Info($"Battery {b.ChargePercent}%" + (b.Charging == true ? "  ·  charging" : b.PluggedIn == true ? "  ·  plugged in" : ""),
                b.RunTimeLeft is { } t ? $"About {(int)t.TotalHours} h {t.Minutes} min left" : null, SymbolRegular.Battery1024, typeof(BatteryPage));
    }

    // ---- mouse profiles

    private IEnumerable<CommandItem> MouseProfileItems(string text)
    {
        var mouse = _services.GetRequiredService<PcWorkbench.App.Mouse.MouseService>();
        foreach (var name in mouse.Profiles.Names.ToList())
        {
            int score = Fuzzy.Best(text, "Mouse profile " + name, ["profile " + name, "mouse " + name, name]);
            if (score <= 0) continue;
            bool active = string.Equals(name, mouse.Profiles.ActiveProfile, StringComparison.OrdinalIgnoreCase);
            yield return new CommandItem
            {
                Title = $"Mouse profile: {name}", Subtitle = active ? "Active now" : "Switch pointer settings and buttons",
                Icon = SymbolRegular.CursorClick24, Kind = "Action", Score = score,
                Run = () => { mouse.ApplyProfile(name); return Task.FromResult(CommandResult.Say($"Mouse profile \"{name}\" applied.")); },
            };
        }
    }

    // ---- actions

    private sealed record ActionEntry(string Name, string[] Aliases, SymbolRegular Icon, string? Confirm, Func<Task<CommandResult>> Run, Func<string?>? Detail = null);

    private IEnumerable<CommandItem> ActionItems(string text)
    {
        var net = _services.GetRequiredService<INetworkService>();
        ActionEntry[] actions =
        [
            new("Clear DNS cache", ["flush dns", "dns"], SymbolRegular.ArrowReset24, null,
                async () => await Task.Run(net.FlushDns) ? CommandResult.Say("DNS cache cleared.") : CommandResult.Say("Couldn't clear the DNS cache.")),
            new("Empty Recycle Bin", ["recycle bin", "trash", "empty bin"], SymbolRegular.Delete24,
                "Permanently deletes everything in the Recycle Bin. Enter again to confirm.",
                async () => await Task.Run(SystemActions.EmptyRecycleBin) ? CommandResult.Say("Recycle Bin emptied.") : CommandResult.Say("Couldn't empty the Recycle Bin."),
                () => SystemActions.RecycleBinSize() is var (bytes, n) && n > 0 ? $"{n:N0} item{(n == 1 ? "" : "s")}, {ByteSize.Format(bytes)}" : "Already empty"),
            new("Scan for junk", ["clean junk", "junk", "clean up", "free space"], SymbolRegular.Broom24, null,
                () => OpenAndRun<CleanerViewModel>(typeof(CleanerPage), vm => vm.ScanCommand)),
            new("Save a settings backup", ["backup", "export settings", "back up settings", "move settings"], SymbolRegular.Save24, null,
                () => OpenAndRun<BackupViewModel>(typeof(SettingsPage), vm => vm.SaveCommand)),
            new("Load a settings backup", ["import settings", "restore settings", "load backup"], SymbolRegular.FolderOpen24, null,
                () => OpenAndRun<BackupViewModel>(typeof(SettingsPage), vm => vm.LoadCommand)),
            new("Check my PC", ["health check", "pc health", "check my pc", "is my pc ok", "is my pc healthy", "what's wrong with my pc", "check everything"], SymbolRegular.HeartPulse24, null,
                () => OpenAndRun<HealthCheckViewModel>(typeof(DashboardPage), vm => vm.CheckCommand)),
            new("Scan for games", ["find games", "installed games", "detect games", "my games"], SymbolRegular.Games24, null,
                () => OpenAndRun<GamesViewModel>(typeof(GamesPage), vm => vm.ScanCommand)),
            new("Add a game folder", ["game folder", "custom game folder", "add games folder"], SymbolRegular.FolderAdd24, null,
                () => OpenAndRun<GamesViewModel>(typeof(GamesPage), vm => vm.AddFolderCommand)),
            new("Scan the registry", ["registry scan"], SymbolRegular.Wrench24, null,
                () => OpenAndRun<RegistryCleanerViewModel>(typeof(RegistryCleanerPage), vm => vm.ScanCommand)),
            new("Check for app updates", ["update apps", "update all", "app updates", "outdated", "upgrade"], SymbolRegular.ArrowCircleUp24, null,
                () => OpenAndRun<AppUpdatesViewModel>(typeof(AppUpdatesPage), vm => vm.CheckCommand),
                () => _services.GetRequiredService<AppUpdatesViewModel>().AvailableCount is var n and >= 0
                    ? (n == 0 ? "Everything was up to date at the last check" : $"{n} app{(n == 1 ? "" : "s")} had updates at the last check")
                    : "Asks winget which apps have newer versions"),
            new("Check for PcWorkbench updates", ["update pcworkbench", "pcworkbench update", "new version", "check for updates", "latest version"],
                SymbolRegular.ArrowCircleUp24, null,
                async () => CommandResult.Say(await _services.GetRequiredService<UpdateService>().CheckAsync(notify: false)),
                () => _services.GetRequiredService<UpdateService>().Newer is { } r
                    ? $"Version {r.Version.ToString(3)} is out · you have {InstallViewModel.Version}"
                    : $"You have {InstallViewModel.Version} · asks GitHub for a newer one"),
            new("Check for driver updates", ["driver updates", "update drivers"], SymbolRegular.ArrowSync24, null,
                () => OpenAndRun<DriversViewModel>(typeof(DriversPage), vm => vm.CheckCommand)),
            new("Test latency", ["ping", "latency", "lag"], SymbolRegular.Timer24, null,
                () => OpenAndRun<NetworkViewModel>(typeof(NetworkPage), vm => vm.TestLatencyCommand)),
            new("Scan Wi-Fi networks", ["wifi scan", "nearby networks"], SymbolRegular.Wifi124, null,
                () => OpenAndRun<NetworkViewModel>(typeof(NetworkPage), vm => vm.ScanCommand)),
            new("Lock PC", ["lock"], SymbolRegular.LockClosed24, null,
                () => { SystemActions.Lock(); return Task.FromResult(CommandResult.Done); }),
            new("Sleep", ["suspend"], SymbolRegular.WeatherMoon24, "Puts the PC to sleep. Enter again to confirm.",
                () => { SystemActions.Sleep(); return Task.FromResult(CommandResult.Done); }),
            new("Restart PC", ["reboot", "restart computer"], SymbolRegular.ArrowClockwise24,
                "Restarts now; unsaved work in other apps is lost. Enter again to confirm.",
                () => { SystemActions.Restart(); return Task.FromResult(CommandResult.Done); }),
            new("Shut down", ["shutdown", "power off", "turn off"], SymbolRegular.Power24,
                "Shuts down now; unsaved work in other apps is lost. Enter again to confirm.",
                () => { SystemActions.ShutDown(); return Task.FromResult(CommandResult.Done); }),
            new("Restart Explorer", ["fix taskbar", "taskbar frozen", "restart shell"], SymbolRegular.ArrowRepeatAll24,
                "Closes and reopens the taskbar and all File Explorer windows. Enter again to confirm.",
                async () => { await Task.Run(SystemActions.RestartExplorer); return CommandResult.Say("Explorer restarted."); }),
        ];
        foreach (var a in actions)
        {
            int score = Fuzzy.Best(text, a.Name, a.Aliases);
            if (score <= 0) continue;
            yield return new CommandItem
            {
                Title = a.Name, Subtitle = a.Detail?.Invoke() ?? "Action", Icon = a.Icon, Kind = "Action", Score = score,
                ConfirmText = a.Confirm, Run = a.Run,
            };
        }
    }

    /// <summary>Opens a page, then starts its scan/check once the page has loaded.</summary>
    private Task<CommandResult> OpenAndRun<TVm>(Type page, Func<TVm, System.Windows.Input.ICommand> pick) where TVm : notnull
    {
        Open(page);
        _ = Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var cmd = pick(_services.GetRequiredService<TVm>());
            if (cmd.CanExecute(null)) cmd.Execute(null);
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        return Task.FromResult(CommandResult.Done);
    }

    // ---- processes

    private string Describe(ProcessSample p)
    {
        if (_descriptions.TryGetValue(p.Name, out var cached)) return cached ?? p.Name;
        string? desc = null;
        try
        {
            if (_processes.GetImagePath(p.Pid) is { } path && File.Exists(path))
                desc = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (string.IsNullOrWhiteSpace(desc)) desc = null;
        _descriptions[p.Name] = desc;
        return desc ?? p.Name;
    }

    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private readonly Dictionary<string, bool> _isWindows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Lives in the Windows folder (svchost, dwm…): shown, but not offered for ending from suggestions.</summary>
    private bool IsWindowsProcess(ProcessSample p)
    {
        if (_isWindows.TryGetValue(p.Name, out bool known)) return known;
        string? path = Safe(() => _processes.GetImagePath(p.Pid));
        // No readable path almost always means a protected system process.
        bool windows = path is null || path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase);
        _isWindows[p.Name] = windows;
        return windows;
    }

    private IEnumerable<CommandItem> KillItems(string arg)
    {
        int self = Environment.ProcessId;
        var groups = _samples
            .Where(p => p.Pid > 4 && p.Pid != self)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                string exe = g.Key;
                int score = Math.Max(Fuzzy.Score(arg, Path.GetFileNameWithoutExtension(exe)), Fuzzy.Score(arg, exe));
                // Only describe plausible matches (reading a file's description is the slow part).
                if (score > 0 || arg.Length >= 3) score = Math.Max(score, Fuzzy.Score(arg, Describe(g.First())) + 5);
                return (Group: g.ToList(), Exe: exe, Score: score);
            })
            .Where(x => x.Score >= 300)
            .OrderByDescending(x => x.Score)
            .Take(5)
            .ToList();

        foreach (var (group, exe, score) in groups)
        {
            var endable = group.Where(p => !_processes.IsCritical(p.Pid, p.Name)).ToList();
            long memory = group.Sum(p => p.PrivateWorkingSet);
            string name = Describe(group[0]);
            if (endable.Count == 0)
            {
                yield return new CommandItem
                {
                    Title = $"{name} ({exe})", Subtitle = "Critical Windows process: PcWorkbench won't end it", Icon = SymbolRegular.ShieldError24,
                    Kind = "Locked", Score = score, Run = () => Task.FromResult(new CommandResult(null, false)),
                };
                continue;
            }
            string what = $"{endable.Count} process{(endable.Count == 1 ? "" : "es")}, {ByteSize.Format(memory)}";
            yield return new CommandItem
            {
                Title = $"End {name}", Subtitle = $"{exe} · {what}", Icon = SymbolRegular.DismissCircle24, Kind = "End", Score = score + 100,
                ConfirmText = $"Ends {what} of {exe}; unsaved work in it is lost. Enter again to confirm.",
                Run = () => EndAsync(endable, exe),
            };
        }
    }

    private async Task<CommandResult> EndAsync(List<ProcessSample> processes, string exe)
    {
        var outcomes = await Task.Run(() => processes.Select(p => _processes.End(p, tree: false)).ToList());
        SampleProcesses();
        int ended = outcomes.Count(o => o.Result is EndResult.Ended or EndResult.NotRunning);
        if (ended == processes.Count) return CommandResult.Say($"Ended {exe}.");
        var failure = outcomes.First(o => o.Result is not (EndResult.Ended or EndResult.NotRunning));
        return CommandResult.Say($"Ended {ended} of {processes.Count}. {failure.Message}");
    }

    /// <summary>"what's using cpu", "memory hogs"… → the top processes, each endable.</summary>
    private IEnumerable<CommandItem> HogItems(string text)
    {
        // "slow to start" / "slow boot" is about start-up time, not what's busy now.
        bool aboutStarting = text.Contains("start", StringComparison.OrdinalIgnoreCase) || text.Contains("boot", StringComparison.OrdinalIgnoreCase);
        bool cpu = !aboutStarting && Fuzzy.Best(text, "what's using cpu", ["cpu hogs", "top cpu", "why is my pc slow", "slow pc"]) >= 650;
        bool mem = !cpu && Fuzzy.Best(text, "what's using memory", ["memory hogs", "ram hogs", "top memory", "what's using ram"]) >= 650;
        if (!cpu && !mem) yield break;
        int self = Environment.ProcessId;
        var byName = _samples
            .Where(p => p.Pid > 4 && p.Pid != self && !_processes.IsCritical(p.Pid, p.Name))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Cpu: g.Sum(p => _cpuNow.GetValueOrDefault(p.Key)), Mem: g.Sum(p => p.PrivateWorkingSet), List: g.ToList()))
            .ToList();
        var top = (cpu ? byName.OrderByDescending(x => x.Cpu) : byName.OrderByDescending(x => x.Mem)).Take(5);
        int score = 1500;
        foreach (var t in top)
        {
            string label = cpu ? $"{t.Cpu:0.#}% CPU" : ByteSize.Format(t.Mem);
            bool windows = IsWindowsProcess(t.List[0]);
            yield return new CommandItem
            {
                Title = $"{Describe(t.List[0])}  ·  {label}",
                Subtitle = windows ? $"{t.Name} · part of Windows · Enter opens Processes" : $"{t.Name} · Enter twice to end it",
                Icon = cpu ? SymbolRegular.DeveloperBoard24 : SymbolRegular.Ram20, Kind = cpu ? "CPU" : "RAM", Score = score--,
                ConfirmText = windows ? null : $"Ends every {t.Name} process; unsaved work in it is lost. Enter again to confirm.",
                Run = windows
                    ? () => { Open(typeof(ProcessesPage)); return Task.FromResult(CommandResult.Done); }
                    : () => EndAsync(t.List, t.Name),
            };
        }
    }

    // ---- paths

    private IEnumerable<CommandItem> PathItems(string text, bool onlyUnlock = false, bool onlyDisk = false)
    {
        string path = Environment.ExpandEnvironmentVariables(text.Trim().Trim('"'));
        if (path.Length < 3 || !Path.IsPathFullyQualified(path) || !(File.Exists(path) || Directory.Exists(path))) yield break;
        bool isDir = Directory.Exists(path);
        string name = Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : path;
        if (!onlyDisk)
            yield return new CommandItem
            {
                Title = $"What's locking {name}?", Subtitle = path, Icon = SymbolRegular.LockOpen24, Kind = "Unlock", Score = 1200,
                Run = async () =>
                {
                    Open(typeof(UnlockerPage));
                    await _services.GetRequiredService<UnlockerViewModel>().CheckPathAsync(path);
                    return CommandResult.Done;
                },
            };
        if (!onlyUnlock && isDir)
            yield return new CommandItem
            {
                Title = $"What's taking space in {name}?", Subtitle = path, Icon = SymbolRegular.DataPie24, Kind = "Disk", Score = 1190,
                Run = () =>
                {
                    Open(typeof(DiskUsagePage));
                    _ = _services.GetRequiredService<DiskUsageViewModel>().ScanPathAsync(path);
                    return Task.FromResult(CommandResult.Done);
                },
            };
        if (!onlyUnlock && !onlyDisk)
            yield return new CommandItem
            {
                Title = $"Show {name} in File Explorer", Subtitle = path, Icon = SymbolRegular.FolderOpen24, Kind = "Open", Score = 1180,
                Run = () =>
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", isDir ? $"\"{path}\"" : $"/select,\"{path}\"") { UseShellExecute = false });
                    return Task.FromResult(CommandResult.Done);
                },
            };
    }

    // ---- services

    private IEnumerable<CommandItem> ServiceItems(Verb verb, string arg)
    {
        var manager = _services.GetRequiredService<IServicesManager>();
        _serviceList ??= Safe(manager.GetServices) ?? [];
        var matches = _serviceList
            .Select(s => (S: s, Score: Math.Max(Fuzzy.Score(arg, s.DisplayName), Fuzzy.Score(arg, s.Name))))
            .Where(x => x.Score >= 600)
            .OrderByDescending(x => x.Score)
            .Take(4)
            .ToList();
        bool admin = Elevation.IsElevated;
        string action = verb switch { Verb.StartService => "Start", Verb.StopService => "Stop", _ => "Restart" };
        string past = verb switch { Verb.StartService => "started", Verb.StopService => "stopped", _ => "restarted" };
        foreach (var (s, score) in matches)
        {
            string? blocked = !admin ? "Needs administrator rights"
                : s.IsProtected && verb != Verb.StartService ? "Core Windows service: locked"
                : verb == Verb.StartService && s.IsRunning ? "Already running"
                : verb == Verb.StopService && s.IsStopped ? "Already stopped"
                : null;
            yield return new CommandItem
            {
                Title = $"{action} service: {s.DisplayName}", Subtitle = blocked ?? $"{s.Name} · {s.State}", Icon = SymbolRegular.Settings24,
                Kind = "Service", Score = score + 50,
                ConfirmText = blocked is null && verb != Verb.StartService
                    ? $"{action}s {s.DisplayName}" + (s.Dependents.Count > 0 ? $" and {s.Dependents.Count} service(s) that depend on it" : "") + ". Enter again to confirm."
                    : null,
                Run = async () =>
                {
                    if (blocked is not null) return CommandResult.Say(blocked);
                    await Task.Run(() =>
                    {
                        if (verb == Verb.StartService) manager.Start(s);
                        else if (verb == Verb.StopService) manager.Stop(s);
                        else manager.Restart(s);
                    });
                    _serviceList = null;
                    return CommandResult.Say($"{s.DisplayName} {past}.");
                },
            };
        }
    }

    // ---- uninstall

    private CommandItem UninstallItem(string arg) => new()
    {
        Title = $"Uninstall \"{arg}\"…", Subtitle = "Opens Installed apps filtered to it; nothing is removed until you confirm there",
        Icon = SymbolRegular.Delete24, Kind = "Page", Score = 1000,
        Run = () =>
        {
            Open(typeof(AppsPage));
            _services.GetRequiredService<AppsViewModel>().Search = arg;
            return Task.FromResult(CommandResult.Done);
        },
    };
}
