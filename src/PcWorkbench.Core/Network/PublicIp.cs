using System.Net;
using System.Net.Sockets;

namespace PcWorkbench.Core.Network;

/// <summary>
/// The address the internet sees for this PC (the router's public address), asked from a plain "what is my IP"
/// service only when the user asks. Nothing else is sent: the request carries no data about the PC.
/// </summary>
public sealed class PublicIp
{
    /// <summary>Tried in order; each answers with just the address as text.</summary>
    public static readonly string[] Services = ["https://api.ipify.org", "https://icanhazip.com"];
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly Func<DateTime> _now;
    private (string Address, DateTime At)? _cached;

    public PublicIp(HttpMessageHandler? handler = null, Func<DateTime>? now = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(6);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PcWorkbench/1.0 (Windows desktop app)");
        _now = now ?? (() => DateTime.Now);
    }

    /// <summary>The last answer if it's recent (asking again within 10 minutes doesn't go online).</summary>
    public string? Cached => _cached is { } c && _now() - c.At < CacheFor ? c.Address : null;

    /// <summary>The public IPv4 address (or IPv6 if that's all there is); null when offline or no service answered sensibly.</summary>
    public async Task<string?> GetAsync(CancellationToken ct = default)
    {
        if (Cached is { } hit) return hit;
        foreach (var url in Services)
        {
            try
            {
                string text = await _http.GetStringAsync(url, ct);
                if (Clean(text) is { } ip)
                {
                    _cached = (ip, _now());
                    return ip;
                }
            }
            catch (HttpRequestException) { }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }   // timed out: try the next one
        }
        return null;
    }

    /// <summary>Only a real public address is accepted (never HTML, an error page, or a private address).</summary>
    public static string? Clean(string text)
    {
        string t = text.Trim();
        if (t.Length is 0 or > 45 || !IPAddress.TryParse(t, out var ip)) return null;
        if (ip.AddressFamily is not (AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)) return null;
        if (IsPrivate(ip)) return null;
        return ip.ToString();
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetworkV6) return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
        byte[] b = ip.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
               || (b[0] == 100 && b[1] is >= 64 and <= 127) || b[0] == 0;
    }

    /// <summary>
    /// What's typed is plainly asking for the IP address (so looking it up online is expected), rather than something
    /// that merely contains "ip".
    /// </summary>
    public static bool IsAskingFor(string query)
    {
        string q = new string(query.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ').ToArray()).Trim();
        q = string.Join(' ', q.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return q is "ip" or "my ip" or "public ip" or "my public ip" or "external ip" or "ip address" or "my ip address"
            or "public ip address" or "whats my ip" or "what is my ip" or "what is my ip address" or "whats my ip address"
            or "what is my public ip" or "whats my public ip";
    }
}
