using System.Collections.Concurrent;
using System.Net;
using PcWorkbench.Core.Common;

namespace PcWorkbench.Core.Connections;

/// <summary>
/// Puts names on IP addresses. First from Windows' own DNS cache (the names programs actually looked up, so
/// "discord.gg" rather than a cloud server's name), then from a reverse lookup as a fallback. Results are remembered.
/// </summary>
public sealed class HostNames
{
    private readonly ConcurrentDictionary<string, string?> _names = new();
    private readonly ConcurrentDictionary<string, byte> _reversePending = new();
    private DateTime _cacheReadAt;

    /// <summary>The best name known now for <paramref name="ip"/>; null until one is found.</summary>
    public string? Get(IPAddress ip) => _names.TryGetValue(ip.ToString(), out var n) ? n : null;

    /// <summary>Reads Windows' DNS cache (at most every 5 seconds) and remembers which name each address came from.</summary>
    public void RefreshFromDnsCache()
    {
        if (DateTime.UtcNow - _cacheReadAt < TimeSpan.FromSeconds(5)) return;
        _cacheReadAt = DateTime.UtcNow;
        var rows = Wmi.Query(@"root\StandardCimv2", "SELECT Entry, Data, Type FROM MSFT_DNSClientCache",
            m => (Entry: m.Str("Entry"), Data: m.Str("Data"), Type: m.Get<ushort>("Type") ?? 0));
        foreach (var (name, ip) in FromCache(rows)) _names[ip] = name;
    }

    /// <summary>A, AAAA rows map an address to the name looked up (Entry). CNAME chains end at the A record but keep the asked-for name.</summary>
    public static IEnumerable<(string Name, string Ip)> FromCache(IEnumerable<(string? Entry, string? Data, ushort Type)> rows) =>
        rows.Where(r => r.Type is 1 or 28 && r.Entry is { Length: > 0 } && r.Data is { Length: > 0 } && IPAddress.TryParse(r.Data, out _))
            .Select(r => (r.Entry!.TrimEnd('.').ToLowerInvariant(), IPAddress.Parse(r.Data!).ToString()));

    /// <summary>Starts a reverse lookup for an address with no name yet (once per address).</summary>
    public void LookupInBackground(IPAddress ip)
    {
        string key = ip.ToString();
        if (_names.ContainsKey(key) || !_reversePending.TryAdd(key, 0)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var lookup = Dns.GetHostEntryAsync(ip);
                if (await Task.WhenAny(lookup, Task.Delay(3000)) == lookup && lookup.Result.HostName is { Length: > 0 } h && h != key)
                    _names.TryAdd(key, h.TrimEnd('.').ToLowerInvariant());
            }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or ArgumentException or AggregateException) { }
        });
    }

    private static readonly HashSet<string> TwoPartSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "co.uk", "org.uk", "ac.uk", "gov.uk", "com.au", "net.au", "org.au", "co.nz", "co.jp", "ne.jp", "or.jp", "co.kr", "com.br",
        "com.cn", "net.cn", "com.tw", "com.hk", "com.sg", "com.my", "com.ph", "co.in", "co.id", "co.za", "com.mx", "com.ar", "com.tr",
        "com.sa", "com.eg", "co.il", "com.ua", "com.pl", "co.th", "com.vn",
    };

    private static readonly Dictionary<string, string> Owners = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1e100.net"] = "Google", ["googleusercontent.com"] = "Google Cloud", ["googlevideo.com"] = "YouTube", ["gvt1.com"] = "Google",
        ["amazonaws.com"] = "Amazon Web Services", ["cloudfront.net"] = "Amazon CloudFront", ["akamaitechnologies.com"] = "Akamai",
        ["akamaiedge.net"] = "Akamai", ["akamai.net"] = "Akamai", ["edgekey.net"] = "Akamai", ["msedge.net"] = "Microsoft",
        ["azureedge.net"] = "Microsoft Azure", ["cloudapp.net"] = "Microsoft Azure", ["cloudapp.azure.com"] = "Microsoft Azure",
        ["fbcdn.net"] = "Facebook", ["steamserver.net"] = "Steam", ["steamcontent.com"] = "Steam", ["valve.net"] = "Steam",
        ["discordapp.net"] = "Discord", ["discord.gg"] = "Discord", ["fastly.net"] = "Fastly", ["cloudflare.com"] = "Cloudflare",
        ["linodeusercontent.com"] = "Linode", ["your-server.de"] = "Hetzner", ["ovh.net"] = "OVH", ["digitalocean.com"] = "DigitalOcean",
    };

    /// <summary>Who runs a hosting domain that doesn't explain itself ("1e100.net" → "Google"); null when the name says enough.</summary>
    public static string? Owner(string mainDomain) => Owners.GetValueOrDefault(mainDomain);

    /// <summary>"edge-star-shv-01-fra3.facebook.com" → "facebook.com"; "news.bbc.co.uk" → "bbc.co.uk".</summary>
    public static string MainDomain(string host)
    {
        var parts = host.TrimEnd('.').ToLowerInvariant().Split('.');
        if (parts.Length <= 2) return string.Join('.', parts);
        string lastTwo = parts[^2] + "." + parts[^1];
        return TwoPartSuffixes.Contains(lastTwo) ? parts[^3] + "." + lastTwo : lastTwo;
    }
}
