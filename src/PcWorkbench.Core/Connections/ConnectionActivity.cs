using System.Net;
using System.Text.Json;

namespace PcWorkbench.Core.Connections;

/// <summary>One place an app talks to: a domain ("discord.com"), or an address when no name is known.</summary>
public sealed record Place
{
    public required string Key { get; init; }
    public string? Domain { get; init; }
    public string? CountryCode { get; init; }
    public string? Country => CountryCode is null ? null : IpCountryDb.CountryName(CountryCode);
    public required IReadOnlyList<IPAddress> Addresses { get; init; }
    public IReadOnlyList<int> Ports { get; init; } = [];
    public int Connections { get; init; }
    public long Sent { get; init; }
    public long Received { get; init; }
    public bool IsLocal { get; init; }
    /// <summary>The app had never talked to this place before (first seen in the last day).</summary>
    public bool IsNew { get; init; }
    public string Display => IsLocal ? "Your home network"
        : Domain is null ? Addresses[0].ToString()
        : HostNames.Owner(Domain) is { } owner ? $"{Domain} ({owner})" : Domain;
}

/// <summary>Everything one program is talking to.</summary>
public sealed record AppActivity
{
    public required string Key { get; init; }
    public required string Name { get; init; }
    public string? Path { get; init; }
    public required IReadOnlyList<int> Pids { get; init; }
    public required IReadOnlyList<Place> Places { get; init; }
    public int Connections => Places.Sum(p => p.Connections);
    public long Sent => Places.Sum(p => p.Sent);
    public long Received => Places.Sum(p => p.Received);
    public bool HasNew => Places.Any(p => p.IsNew);
    public IReadOnlyList<string> Countries => Places.Where(p => p.Country is not null).Select(p => p.Country!).Distinct().ToList();
}

/// <summary>Process name and exe path for a process id.</summary>
public sealed record ProcessIdentity(string Name, string? Path);

/// <summary>Turns open connections and traffic totals into "which app talks to which place".</summary>
public static class ConnectionActivity
{
    /// <summary>Connection states that mean talking (not just listening for others).</summary>
    private static readonly HashSet<string> Talking = ["Established", "SynSent", "SynReceived", "CloseWait", "FinWait1", "FinWait2", "LastAck", "Closing"];

    public static IReadOnlyList<AppActivity> Build(
        IEnumerable<TcpConnection> connections,
        IEnumerable<TrafficTotal> traffic,
        Func<int, ProcessIdentity?> process,
        Func<IPAddress, string?> hostName,
        Func<IPAddress, string?> country,
        PlaceHistory? history = null,
        DateTime? now = null)
    {
        var t = now ?? DateTime.Now;
        // (pid, remote ip) → connection count, ports, bytes
        var flows = new Dictionary<(int Pid, IPAddress Ip), (int Count, HashSet<int> Ports, long Sent, long Received)>();
        foreach (var c in connections)
        {
            if (!Talking.Contains(c.State) || c.Pid <= 4) continue;
            var ip = Norm(c.Remote.Address);
            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) continue;
            var f = flows.TryGetValue((c.Pid, ip), out var v) ? v : (Count: 0, Ports: new HashSet<int>(), Sent: 0L, Received: 0L);
            f.Ports.Add(c.Remote.Port);
            flows[(c.Pid, ip)] = (f.Count + 1, f.Ports, f.Sent, f.Received);
        }
        foreach (var tr in traffic)
        {
            var ip = Norm(tr.Remote);
            if (IPAddress.IsLoopback(ip) || tr.Pid <= 4) continue;
            var f = flows.TryGetValue((tr.Pid, ip), out var v) ? v : (Count: 0, Ports: new HashSet<int>(), Sent: 0L, Received: 0L);
            flows[(tr.Pid, ip)] = (f.Count, f.Ports, f.Sent + tr.Sent, f.Received + tr.Received);
        }

        var apps = new List<AppActivity>();
        foreach (var byApp in flows.GroupBy(f => process(f.Key.Pid) is { } p ? AppKey(p) : $"pid:{f.Key.Pid}"))
        {
            var pids = byApp.Select(f => f.Key.Pid).Distinct().OrderBy(p => p).ToList();
            var who = pids.Select(process).FirstOrDefault(p => p is not null);
            string appKey = byApp.Key;

            var places = new List<Place>();
            foreach (var byPlace in byApp.GroupBy(f => PlaceKey(f.Key.Ip, hostName)))
            {
                var ips = byPlace.Select(f => f.Key.Ip).Distinct().ToList();
                bool local = ConnectionTable.IsLocal(ips[0]);
                string? host = local ? null : ips.Select(hostName).FirstOrDefault(h => h is not null);
                string? domain = host is null ? null : HostNames.MainDomain(host);
                string? cc = local ? null : ips.Select(country).FirstOrDefault(c => c is not null);
                bool isNew = !local && domain is not null && history is not null && history.See(appKey, domain, t);
                places.Add(new Place
                {
                    Key = byPlace.Key, Domain = domain, CountryCode = cc, Addresses = ips, IsLocal = local, IsNew = isNew,
                    Ports = byPlace.SelectMany(f => f.Value.Ports).Distinct().Order().ToList(),
                    Connections = byPlace.Sum(f => f.Value.Count),
                    Sent = byPlace.Sum(f => f.Value.Sent), Received = byPlace.Sum(f => f.Value.Received),
                });
            }
            apps.Add(new AppActivity
            {
                Key = appKey, Name = who?.Name ?? $"Process {pids[0]} (ended)", Path = who?.Path, Pids = pids,
                Places = places.OrderByDescending(p => p.IsNew).ThenByDescending(p => p.Sent + p.Received).ThenByDescending(p => p.Connections).ThenBy(p => p.Display).ToList(),
            });
        }
        return apps.OrderByDescending(a => a.Sent + a.Received).ThenByDescending(a => a.Connections).ThenBy(a => a.Name).ToList();
    }

    public static string AppKey(ProcessIdentity p) => (p.Path ?? p.Name).ToLowerInvariant();

    private static string PlaceKey(IPAddress ip, Func<IPAddress, string?> hostName)
    {
        if (ConnectionTable.IsLocal(ip)) return "local";
        return hostName(ip) is { } h ? "d:" + HostNames.MainDomain(h) : "ip:" + ip;
    }

    private static IPAddress Norm(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
}

/// <summary>
/// Remembers which domains each app has talked to, so a new one can be tagged "New". An app's first day is its
/// baseline: nothing is tagged until the app has been seen for an hour.
/// </summary>
public sealed class PlaceHistory
{
    public static readonly TimeSpan NewFor = TimeSpan.FromDays(1);
    private static readonly TimeSpan Settle = TimeSpan.FromHours(1);
    private readonly string? _path;
    private readonly Lock _lock = new();
    private Data _data;
    private bool _dirty;

    private sealed class Data
    {
        public Dictionary<string, DateTime> Apps { get; set; } = [];
        public Dictionary<string, Dictionary<string, DateTime>> Places { get; set; } = [];
    }

    public PlaceHistory(string? path)
    {
        _path = path;
        _data = Load(path);
    }

    /// <summary>Records that <paramref name="app"/> talked to <paramref name="domain"/>; true if that's new (see class notes).</summary>
    public bool See(string app, string domain, DateTime now)
    {
        lock (_lock)
        {
            if (!_data.Apps.TryGetValue(app, out var appFirst))
            {
                _data.Apps[app] = appFirst = now;
                _dirty = true;
            }
            if (!_data.Places.TryGetValue(app, out var places)) _data.Places[app] = places = new(StringComparer.OrdinalIgnoreCase);
            if (!places.TryGetValue(domain, out var first))
            {
                places[domain] = first = now;
                _dirty = true;
            }
            return first - appFirst >= Settle && now - first < NewFor;
        }
    }

    public void Save()
    {
        if (_path is null) return;
        lock (_lock)
        {
            if (!_dirty) return;
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
                string tmp = _path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_data));
                File.Move(tmp, _path, overwrite: true);
                _dirty = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Data Load(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path) && JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) is { } d)
            {
                // Comparers aren't saved; restore case-insensitive domain lookups.
                d.Places = d.Places.ToDictionary(kv => kv.Key, kv => new Dictionary<string, DateTime>(kv.Value, StringComparer.OrdinalIgnoreCase));
                return d;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return new Data();
    }
}
