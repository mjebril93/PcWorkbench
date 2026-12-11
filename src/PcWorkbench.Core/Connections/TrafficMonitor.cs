using System.Net;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace PcWorkbench.Core.Connections;

/// <summary>Bytes sent and received between one process and one remote address.</summary>
public sealed record TrafficTotal(int Pid, IPAddress Remote, long Sent, long Received);

/// <summary>Adds up traffic per (process, remote address). Thread-safe; fed by <see cref="TrafficMonitor"/>.</summary>
public sealed class TrafficCounter
{
    private readonly Dictionary<(int Pid, IPAddress Ip), (long Sent, long Received)> _totals = new();
    private readonly Lock _lock = new();

    public DateTime Since { get; private set; } = DateTime.Now;

    public void Add(int pid, IPAddress remote, bool sent, long bytes)
    {
        if (bytes <= 0) return;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        lock (_lock)
        {
            _totals.TryGetValue((pid, remote), out var t);
            _totals[(pid, remote)] = sent ? (t.Sent + bytes, t.Received) : (t.Sent, t.Received + bytes);
        }
    }

    public IReadOnlyList<TrafficTotal> Snapshot()
    {
        lock (_lock) return _totals.Select(kv => new TrafficTotal(kv.Key.Pid, kv.Key.Ip, kv.Value.Sent, kv.Value.Received)).ToList();
    }

    public void Reset()
    {
        lock (_lock) { _totals.Clear(); Since = DateTime.Now; }
    }
}

/// <summary>
/// Counts network traffic per process and remote address using Windows' own network tracing
/// (Microsoft-Windows-Kernel-Network). Needs administrator rights; read-only.
/// </summary>
public sealed class TrafficMonitor : IDisposable
{
    private static readonly Guid KernelNetwork = new("7DD42A49-5329-4832-8DFD-43D979153A88");

    private readonly string _sessionName;
    private TraceEventSession? _session;
    private Thread? _thread;

    public TrafficMonitor(string sessionName = "PcWorkbench-Network") => _sessionName = sessionName;

    public TrafficCounter Counter { get; } = new();
    public bool IsRunning => _session is not null;
    public string? Error { get; private set; }

    /// <summary>Starts counting. Returns false (with <see cref="Error"/>) when not elevated or tracing isn't available.</summary>
    public bool Start()
    {
        if (_session is not null) return true;
        try
        {
            // A session left behind by a crash has the same name; this replaces it.
            var session = new TraceEventSession(_sessionName) { StopOnDispose = true };
            session.EnableProvider(KernelNetwork, TraceEventLevel.Informational, ulong.MaxValue);
            var parser = new RegisteredTraceEventParser(session.Source);
            parser.All += OnEvent;
            _session = session;
            Counter.Reset();
            _thread = new Thread(() =>
            {
                try { session.Source.Process(); }
                catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { Error = e.Message; }
            }) { IsBackground = true, Name = "PcWorkbench network tracing" };
            _thread.Start();
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Error = e.Message;
            _session?.Dispose();
            _session = null;
            return false;
        }
    }

    // 10/11 TCP IPv4 send/receive, 26/27 TCP IPv6, 42/43 UDP IPv4, 58/59 UDP IPv6. Each carries PID, size, daddr (remote).
    private void OnEvent(TraceEvent e)
    {
        int id = (int)e.ID;
        bool? sent = id switch { 10 or 26 or 42 or 58 => true, 11 or 27 or 43 or 59 => false, _ => null };
        if (sent is null) return;
        try
        {
            if (ToInt(e.PayloadByName("PID")) is not { } pid || ToInt(e.PayloadByName("size")) is not { } size) return;
            if (ToAddress(e.PayloadByName("daddr")) is not { } remote) return;
            Counter.Add(pid, remote, sent.Value, size);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidCastException or FormatException) { }
    }

    private static int? ToInt(object? v) => v switch
    {
        int i => i, uint u => (int)u, long l => (int)l, ulong ul => (int)ul, short s => s, ushort us => us,
        string str when int.TryParse(str, out var p) => p,
        _ => null,
    };

    /// <summary>The tracing library gives addresses as text, numbers or bytes depending on the event version.</summary>
    public static IPAddress? ToAddress(object? v) => v switch
    {
        IPAddress ip => ip,
        string s when IPAddress.TryParse(s, out var ip) => ip,
        byte[] { Length: 4 or 16 } b => new IPAddress(b),
        int i => new IPAddress(BitConverter.GetBytes(i)),
        uint u => new IPAddress(BitConverter.GetBytes(u)),
        _ => null,
    };

    public void Dispose()
    {
        try { _session?.Dispose(); }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        _session = null;
    }
}
