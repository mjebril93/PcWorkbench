using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PcWorkbench.Core.Remote;

/// <summary>A request from a phone, already read off the network.</summary>
public sealed record RemoteRequest(
    string Method,
    string Path,
    IReadOnlyDictionary<string, string> Query,
    IReadOnlyDictionary<string, string> Headers,
    string Body,
    IPAddress Remote,
    string? Key);

public sealed record RemoteResponse(int Status, string ContentType, byte[] Body, string? SetCookie = null, string? Location = null)
{
    public static RemoteResponse Text(int status, string text) => new(status, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));
    public static RemoteResponse Html(int status, string html) => new(status, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html));
    public static RemoteResponse Json<T>(int status, T value) => new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value, RemoteApi.JsonOptions));
}

public sealed record RemoteDrive(string Name, string Free, double UsedPercent);

/// <summary>
/// A busy program (all its processes together). <see cref="Ids"/> lists them as "pid:start time" (start times are
/// too big for JavaScript numbers, so it's text).
/// </summary>
public sealed record RemoteProcess(string Ids, string Name, int Count, double Cpu, double MemoryMb, bool CanEnd)
{
    public static string FormatIds(IEnumerable<(int Pid, long Created)> ids) =>
        string.Join(",", ids.Select(i => i.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + i.Created.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public static IReadOnlyList<(int Pid, long Created)> ParseIds(string? text)
    {
        var list = new List<(int, long)>();
        foreach (var part in (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(64))
        {
            var bits = part.Split(':');
            if (bits.Length == 2 && int.TryParse(bits[0], out int pid) && long.TryParse(bits[1], out long created)) list.Add((pid, created));
        }
        return list;
    }
}

/// <summary>What the phone shows; refreshed every couple of seconds while the page is open.</summary>
public sealed record RemoteStatus(
    string PcName,
    string Uptime,
    float? CpuTemp,
    float? CpuLoad,
    float? GpuTemp,
    float? GpuLoad,
    double RamPercent,
    double? Watts,
    string? Game,
    IReadOnlyList<RemoteDrive> Drives,
    IReadOnlyList<RemoteProcess> Processes);

/// <summary>The PC side of the remote: reads status and carries out actions. The App implements it with the real PC.</summary>
public interface IRemoteHost
{
    RemoteStatus Status();
    /// <summary>Runs an action from <see cref="RemoteApi.Actions"/> and returns a short message for the phone.</summary>
    string Run(string action);
    /// <summary>Ends a program's processes (re-checking each start time and protection) and returns a short message.</summary>
    string End(IReadOnlyList<(int Pid, long Created)> processes, string name);
    /// <summary>Notes what a phone did, for the activity list on the PC.</summary>
    void Log(PairedDevice device, string what);
    /// <summary>A phone was just paired.</summary>
    void Paired(PairedDevice device);
}

/// <summary>
/// Handles every request to the phone remote. Only home-network addresses are served at all; everything except
/// pairing needs a paired phone's key; actions also need a same-page request (custom header, matching origin), so a
/// web page in the phone's browser can't trigger them.
/// </summary>
public sealed class RemoteApi
{
    public const string CookieName = "pcwb_key";
    public const string ActionHeader = "X-PcWorkbench";

    /// <summary>Action name → what it does, in the phone's words. Power actions ask on the phone first.</summary>
    public static readonly IReadOnlyDictionary<string, string> Actions = new Dictionary<string, string>
    {
        ["lock"] = "Locked the PC",
        ["sleep"] = "Put the PC to sleep",
        ["restart"] = "Restarted the PC",
        ["shutdown"] = "Shut down the PC",
        ["mute"] = "Mute on/off",
        ["volume_up"] = "Volume up",
        ["volume_down"] = "Volume down",
        ["play_pause"] = "Play/pause",
        ["next"] = "Next track",
        ["previous"] = "Previous track",
    };

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly DeviceStore _devices;
    private readonly Func<PairingCode?> _code;
    private readonly IRemoteHost _host;
    private readonly Func<DateTime> _now;

    public RemoteApi(DeviceStore devices, Func<PairingCode?> currentCode, IRemoteHost host, Func<DateTime>? now = null)
    {
        _devices = devices;
        _code = currentCode;
        _host = host;
        _now = now ?? (() => DateTime.Now);
    }

    public RemoteResponse Handle(RemoteRequest r)
    {
        if (!HomeNetwork.IsHome(r.Remote)) return RemoteResponse.Text(403, "Only devices on this home network can use PcWorkbench's phone remote.");

        var device = _devices.Find(r.Key, _now());
        string path = r.Path.TrimEnd('/');
        if (path.Length == 0) path = "/";

        switch (r.Method, path)
        {
            case ("GET", "/"):
                return RemoteResponse.Html(200, device is null ? Page("pair.html").Replace("{{error}}", "") : Page("phone.html"));
            case ("GET", "/pair"):
                // Without a code (an old bookmark, a paired phone) just go to the main page.
                return string.IsNullOrWhiteSpace(r.Query.GetValueOrDefault("code"))
                    ? new RemoteResponse(303, "text/plain", [], Location: "/")
                    : Pair(r, r.Query.GetValueOrDefault("code"));
            case ("POST", "/pair"):
                return Pair(r, FormValue(r.Body, "code"));
            case ("GET", "/manifest.json"):
                return new RemoteResponse(200, "application/manifest+json", Encoding.UTF8.GetBytes(
                    """{"name":"PcWorkbench remote","short_name":"PcWorkbench","display":"standalone","start_url":"/","background_color":"#101418","theme_color":"#101418"}"""));
        }

        if (!path.StartsWith("/api/", StringComparison.Ordinal)) return RemoteResponse.Text(404, "Not found.");
        if (device is null) return RemoteResponse.Json(401, new { error = "This phone isn't paired. Open PcWorkbench → Phone remote on the PC to pair it." });

        if (r.Method == "GET" && path == "/api/status") return RemoteResponse.Json(200, _host.Status());
        if (r.Method != "POST") return RemoteResponse.Text(405, "Not allowed.");
        if (!SamePage(r)) return RemoteResponse.Json(403, new { error = "Refused: this request didn't come from the PcWorkbench page." });

        try
        {
            using var body = JsonDocument.Parse(r.Body.Length == 0 ? "{}" : r.Body);
            var root = body.RootElement;
            switch (path)
            {
                case "/api/action":
                {
                    string action = root.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString()! : "";
                    if (!Actions.TryGetValue(action, out var what)) return RemoteResponse.Json(400, new { error = "Unknown action." });
                    _host.Log(device, what);
                    return RemoteResponse.Json(200, new { message = _host.Run(action) });
                }
                case "/api/end":
                {
                    var ids = RemoteProcess.ParseIds(root.TryGetProperty("ids", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null);
                    if (ids.Count == 0) return RemoteResponse.Json(400, new { error = "Which program?" });
                    string name = root.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()! : "the program";
                    if (name.Length > 80) name = name[..80];
                    string ended = _host.End(ids, name);   // throws with the reason when nothing could be ended
                    _host.Log(device, ended);
                    return RemoteResponse.Json(200, new { message = ended });
                }
                case "/api/forget":
                    _devices.Remove(device.Id);
                    _host.Log(device, "Unpaired itself");
                    return RemoteResponse.Json(200, new { message = "This phone is no longer paired." }) with { SetCookie = $"{CookieName}=; Path=/; Max-Age=0; HttpOnly; SameSite=Strict" };
                default:
                    return RemoteResponse.Text(404, "Not found.");
            }
        }
        catch (JsonException)
        {
            return RemoteResponse.Json(400, new { error = "Couldn't read the request." });
        }
        catch (InvalidOperationException e)
        {
            return RemoteResponse.Json(409, new { error = e.Message });
        }
    }

    private RemoteResponse Pair(RemoteRequest r, string? code)
    {
        var now = _now();
        if (_code() is not { } current || !current.TryUse(code, now))
        {
            string why = _code() is { } c && c.IsValid(now)
                ? "That code didn't match. Check the code on the PC and try again."
                : "That code has expired or was already used. On the PC, open PcWorkbench → Phone remote for a new one.";
            return RemoteResponse.Html(403, Page("pair.html").Replace("{{error}}", WebUtility.HtmlEncode(why)));
        }
        var (device, key) = _devices.Add(DeviceStore.NameFrom(r.Headers.GetValueOrDefault("User-Agent")), now);
        _host.Paired(device);
        return new RemoteResponse(303, "text/plain", [], $"{CookieName}={key}; Path=/; Max-Age=31536000; HttpOnly; SameSite=Strict", "/");
    }

    /// <summary>Actions must carry our custom header (a cross-site page can't add it without permission) and, when the browser says where it came from, come from this same address.</summary>
    private static bool SamePage(RemoteRequest r)
    {
        if (r.Headers.GetValueOrDefault(ActionHeader) != "1") return false;
        if (r.Headers.GetValueOrDefault("Origin") is { Length: > 0 } origin)
            return Uri.TryCreate(origin, UriKind.Absolute, out var o) && r.Headers.GetValueOrDefault("Host") is { } host
                   && string.Equals(o.Authority, host, StringComparison.OrdinalIgnoreCase);
        return true;
    }

    private static string? FormValue(string body, string name)
    {
        foreach (var part in body.Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq > 0 && part[..eq] == name) return WebUtility.UrlDecode(part[(eq + 1)..]);
        }
        return null;
    }

    private static readonly Dictionary<string, string> Pages = [];

    /// <summary>The phone's web pages, built into PcWorkbench (nothing is loaded from the internet).</summary>
    public static string Page(string name)
    {
        lock (Pages)
        {
            if (Pages.TryGetValue(name, out var cached)) return cached;
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("PcWorkbench.Core.Remote." + name)
                          ?? throw new InvalidOperationException("Missing page " + name);
            using var reader = new StreamReader(s);
            return Pages[name] = reader.ReadToEnd();
        }
    }
}
