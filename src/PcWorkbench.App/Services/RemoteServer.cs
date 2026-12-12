using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows;
using PcWorkbench.App.CommandBar;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Hardware;
using PcWorkbench.Core.Processes;
using PcWorkbench.Core.Remote;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Services;

/// <summary>One thing a phone did, for the activity list.</summary>
public sealed record RemoteActivity(DateTime Time, string Device, string What);

/// <summary>
/// The phone remote: a small web server on the home network (off until the user turns it on; needs administrator).
/// Requests are handled by <see cref="RemoteApi"/>; this class reads them off the network and carries out actions.
/// </summary>
public sealed class RemoteServer : IRemoteHost, IDisposable
{
    private const int MaxBody = 16 * 1024;
    private readonly ISettingsStore _settings;
    private readonly IProcessService _processes;
    private readonly IHardwareMonitorService _monitor;
    private readonly EnergyRecorder _energy;
    private readonly GameWatcher _games;
    private readonly TrayService _tray;
    private readonly CpuUsageTracker _cpu = new();
    private readonly Lock _lock = new();
    private readonly List<RemoteActivity> _activity = [];
    private readonly RemoteApi _api;
    private HttpListener? _listener;
    private PairingCode? _code;
    private bool _sensorsHeld;
    private DateTime _lastStatus;
    private Timer? _sensorTimer;

    public RemoteServer(ISettingsStore settings, IProcessService processes, IHardwareMonitorService monitor, EnergyRecorder energy,
        GameWatcher games, TrayService tray)
    {
        _settings = settings;
        _processes = processes;
        _monitor = monitor;
        _energy = energy;
        _games = games;
        _tray = tray;
        string folder = Environment.GetEnvironmentVariable("PCWORKBENCH_SETTINGS_DIR") is { Length: > 0 } dir
            ? dir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench");
        Devices = new DeviceStore(Path.Combine(folder, "remote-devices.json"));
        _api = new RemoteApi(Devices, () => _code, this);
    }

    public DeviceStore Devices { get; }
    public bool IsRunning => _listener?.IsListening == true;
    public int Port => _settings.Current.RemotePort is > 1024 and < 65536 ? _settings.Current.RemotePort : RemoteNetwork.DefaultPort;
    public PairingCode? Code => _code;
    public string? Error { get; private set; }

    public IReadOnlyList<RemoteActivity> Activity
    {
        get { lock (_lock) return _activity.ToList(); }
    }

    /// <summary>Raised (on any thread) when it starts or stops, a phone pairs, or something happens.</summary>
    public event EventHandler? Changed;

    /// <summary>Starts the server if the user turned it on (called at startup).</summary>
    public void StartIfEnabled()
    {
        if (_settings.Current.RemoteEnabled) Start();
    }

    public bool Start()
    {
        if (IsRunning) return true;
        Error = null;
        // Test copies can listen on this PC only (no admin, no firewall rule): PCWORKBENCH_REMOTE_LOCALHOST=1.
        bool localOnly = Environment.GetEnvironmentVariable("PCWORKBENCH_REMOTE_LOCALHOST") == "1";
        if (!Elevation.IsElevated && !localOnly)
        {
            Error = "Needs administrator: Windows only lets programs running as administrator accept connections from other devices.";
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }
        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add(localOnly ? $"http://localhost:{Port}/" : $"http://+:{Port}/");
            listener.Start();
            _listener = listener;
            if (!localOnly) RemoteNetwork.AllowThroughFirewall(Port);
            _ = Task.Run(() => LoopAsync(listener));
        }
        catch (Exception e) when (e is HttpListenerException or InvalidOperationException)
        {
            Error = e is HttpListenerException { ErrorCode: 32 or 183 }
                ? $"Port {Port} is already used by another program."
                : "Couldn't start: " + e.Message;
            try { _listener?.Close(); } catch (ObjectDisposedException) { }
            _listener = null;
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }
        NewCode();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Stop()
    {
        var l = _listener;
        _listener = null;
        _code = null;
        try { l?.Close(); } catch (ObjectDisposedException) { }
        if (l is not null && Environment.GetEnvironmentVariable("PCWORKBENCH_REMOTE_LOCALHOST") != "1") RemoteNetwork.RemoveFirewallRule();
        ReleaseSensors();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A fresh pairing code (the old one stops working).</summary>
    public PairingCode NewCode()
    {
        _code = new PairingCode(DateTime.Now);
        Changed?.Invoke(this, EventArgs.Empty);
        return _code;
    }

    private async Task LoopAsync(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => Serve(ctx));
        }
    }

    private void Serve(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            string body = "";
            if (req.HasEntityBody)
            {
                if (req.ContentLength64 > MaxBody) { Send(res, RemoteResponse.Text(413, "Too big.")); return; }
                var buffer = new char[MaxBody + 1];
                using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
                int n = reader.ReadBlock(buffer, 0, buffer.Length);
                if (n > MaxBody) { Send(res, RemoteResponse.Text(413, "Too big.")); return; }
                body = new string(buffer, 0, n);
            }
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? k in req.Headers.AllKeys)
                if (k is not null && req.Headers[k] is { } v) headers[k] = v;
            var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string? k in req.QueryString.AllKeys)
                if (k is not null && req.QueryString[k] is { } v) query[k] = v;

            var request = new RemoteRequest(req.HttpMethod, req.Url?.AbsolutePath ?? "/", query, headers, body,
                req.RemoteEndPoint?.Address ?? IPAddress.None, req.Cookies[RemoteApi.CookieName]?.Value);
            Send(res, _api.Handle(request));
        }
        catch (Exception e) when (e is IOException or HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            try { res.Abort(); } catch (ObjectDisposedException) { }
        }
    }

    private static void Send(HttpListenerResponse res, RemoteResponse r)
    {
        res.StatusCode = r.Status;
        res.ContentType = r.ContentType;
        res.Headers["Cache-Control"] = "no-store";
        res.Headers["X-Content-Type-Options"] = "nosniff";
        res.Headers["X-Frame-Options"] = "DENY";
        res.Headers["Referrer-Policy"] = "no-referrer";
        res.Headers["Content-Security-Policy"] = "default-src 'self'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src 'self' data:; frame-ancestors 'none'";
        if (r.SetCookie is not null) res.Headers.Add("Set-Cookie", r.SetCookie);
        if (r.Location is not null) res.RedirectLocation = r.Location;
        res.ContentLength64 = r.Body.Length;
        res.OutputStream.Write(r.Body);
        res.Close();
    }

    // ------------------------------------------------------------------ IRemoteHost

    public RemoteStatus Status()
    {
        HoldSensors();
        var h = _monitor.Latest.Headline;
        var (total, available) = SystemInfoService.ReadMemory();
        var samples = _processes.Sample();
        var cpu = _cpu.Update(samples, DateTime.UtcNow.Ticks, Environment.ProcessorCount);
        int self = Environment.ProcessId;
        // One row per program (Chrome's many processes together), busiest first.
        var busy = samples
            .Where(p => p.Pid > 4 && p.SessionId != 0 && p.Pid != self)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Procs: g.ToList(), Cpu: g.Sum(p => cpu.GetValueOrDefault(p.Key)), Mem: g.Sum(p => p.PrivateWorkingSet)))
            .OrderByDescending(x => Math.Floor(x.Cpu / 5)).ThenByDescending(x => x.Mem)   // 5% steps keep idle programs from swapping places
            .Take(8)
            .Select(x => new RemoteProcess(RemoteProcess.FormatIds(x.Procs.Select(p => (p.Pid, p.CreateTime))), TimelineAnalysis.Friendly(x.Name),
                x.Procs.Count, Math.Round(x.Cpu, 1), Math.Round(x.Mem / 1048576.0), x.Procs.All(p => !_processes.IsCritical(p.Pid, p.Name))))
            .ToList();
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady && d.TotalSize > 0)
            .Select(d => new RemoteDrive(d.Name.TrimEnd('\\'), ByteSize.Format(d.AvailableFreeSpace), 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize))
            .ToList();
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        string uptime = up.TotalDays >= 1 ? $"{(int)up.TotalDays} d {up.Hours} h" : up.TotalHours >= 1 ? $"{(int)up.TotalHours} h {up.Minutes} min" : $"{up.Minutes} min";
        return new RemoteStatus(Environment.MachineName, uptime, h.CpuTemp, h.CpuLoad, h.GpuTemp, h.GpuLoad,
            total > 0 ? 100.0 * (total - available) / total : 0, _energy.NowWatts(_monitor.Latest), _games.NowPlaying, drives, busy);
    }

    public string Run(string action)
    {
        switch (action)
        {
            case "lock": SystemActions.Lock(); return "Locked";
            case "sleep": Later(SystemActions.Sleep); return "Going to sleep…";
            case "restart": Later(SystemActions.Restart); return "Restarting…";
            case "shutdown": Later(SystemActions.ShutDown); return "Shutting down…";
            case "mute": MediaKeys.Press(MediaKeys.Mute); return "Mute on/off";
            case "volume_up": MediaKeys.Press(MediaKeys.VolumeUp, 2); return "Volume up";
            case "volume_down": MediaKeys.Press(MediaKeys.VolumeDown, 2); return "Volume down";
            case "play_pause": MediaKeys.Press(MediaKeys.PlayPause); return "Play/pause";
            case "next": MediaKeys.Press(MediaKeys.Next); return "Next track";
            case "previous": MediaKeys.Press(MediaKeys.Previous); return "Previous track";
            default: throw new InvalidOperationException("Unknown action.");
        }

        // Give the answer time to reach the phone before the PC goes away.
        static void Later(Action a) => _ = Task.Delay(1500).ContinueWith(_ => a(), TaskScheduler.Default);
    }

    public string End(IReadOnlyList<(int Pid, long Created)> processes, string name)
    {
        int ended = 0;
        string? problem = null;
        foreach (var (pid, created) in processes)
        {
            if (pid == Environment.ProcessId) { problem = "That's PcWorkbench itself."; continue; }
            var outcome = _processes.End(pid, created, name, tree: false);
            if (outcome.Result is EndResult.Ended or EndResult.NotRunning) ended++;
            else problem ??= outcome.Message;
        }
        if (ended == 0 && problem is not null) throw new InvalidOperationException(problem);
        return problem is null ? $"Ended {name}" : $"Ended {name}, but not all of it: {problem}";
    }

    public void Log(PairedDevice device, string what)
    {
        lock (_lock)
        {
            _activity.Insert(0, new RemoteActivity(DateTime.Now, device.Name, what));
            if (_activity.Count > 50) _activity.RemoveAt(_activity.Count - 1);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Paired(PairedDevice device)
    {
        Log(device, "Paired");
        _code = null;   // used up: the page shows a "new code" button
        _tray.Notify("New phone paired", $"{device.Name} can now control this PC. Not you? Remove it in PcWorkbench → Phone remote.", warning: false,
            onClick: () => Application.Current.Dispatcher.Invoke(() => ((App)Application.Current).ShowMainWindow(typeof(Views.Pages.RemotePage))));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Sensors run only while a phone is looking (the page asks every 2.5 s); released after 30 s of quiet.
    private void HoldSensors()
    {
        lock (_lock)
        {
            _lastStatus = DateTime.UtcNow;
            if (_sensorsHeld) return;
            _sensorsHeld = true;
            _monitor.Acquire();
            _sensorTimer ??= new Timer(_ => { if (DateTime.UtcNow - _lastStatus > TimeSpan.FromSeconds(30)) ReleaseSensors(); }, null, 10_000, 10_000);
        }
    }

    private void ReleaseSensors()
    {
        lock (_lock)
        {
            if (!_sensorsHeld) return;
            _sensorsHeld = false;
            _monitor.Release();
        }
    }

    public void Dispose()
    {
        var l = _listener;
        _listener = null;
        try { l?.Close(); } catch (ObjectDisposedException) { }
        _sensorTimer?.Dispose();
        ReleaseSensors();
    }
}

/// <summary>Presses the keyboard's media and volume keys, the same as the keys on a media keyboard (Windows shows its volume pop-up).</summary>
internal static class MediaKeys
{
    public const ushort Mute = 0xAD, VolumeDown = 0xAE, VolumeUp = 0xAF, Next = 0xB0, Previous = 0xB1, PlayPause = 0xB3;

    public static void Press(ushort key, int times = 1)
    {
        var inputs = new List<Input>();
        for (int i = 0; i < times; i++)
        {
            inputs.Add(Key(key, up: false));
            inputs.Add(Key(key, up: true));
        }
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>());
    }

    private static Input Key(ushort vk, bool up) => new() { Type = 1, Ki = new KeybdInput { Vk = vk, Flags = up ? 2u : 0u } };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public KeybdInput Ki;
        private readonly long _pad;   // the union is as big as a mouse input (32 bytes); 40 bytes in all on 64-bit
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
