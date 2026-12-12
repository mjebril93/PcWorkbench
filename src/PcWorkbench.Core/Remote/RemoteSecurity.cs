using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PcWorkbench.Core.Remote;

/// <summary>Who may talk to the phone remote: only devices on the home network, and only paired ones for anything but pairing.</summary>
public static class HomeNetwork
{
    /// <summary>
    /// Private (home network) addresses: 10.x, 172.16–31.x, 192.168.x, link-local, IPv6 local ranges, and this PC itself.
    /// Anything from the internet is refused even if a router forwards it.
    /// </summary>
    public static bool IsHome(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;   // fe80::/10, fc00::/7
        }
        return false;
    }
}

/// <summary>
/// A short-lived code to pair a phone: a long one inside the QR code, and a 6-digit one to type by hand.
/// Single use, valid 10 minutes, and thrown away after 5 wrong tries.
/// </summary>
public sealed class PairingCode
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public const int MaxWrongTries = 5;

    private int _wrong;

    public PairingCode(DateTime now)
    {
        Long = Base64Url(RandomNumberGenerator.GetBytes(18));
        Short = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
        Expires = now + Lifetime;
    }

    public string Long { get; }
    public string Short { get; }
    public DateTime Expires { get; }
    public bool Used { get; private set; }
    public bool Spent => Used || _wrong >= MaxWrongTries;

    public bool IsValid(DateTime now) => !Spent && now < Expires;

    /// <summary>Checks a code from the phone (either form). A right code is used up; a wrong one counts towards the limit.</summary>
    public bool TryUse(string? code, DateTime now)
    {
        if (!IsValid(now) || string.IsNullOrWhiteSpace(code)) return false;
        code = code.Trim().Replace(" ", "");
        bool ok = FixedEquals(code, Long) || FixedEquals(code, Short);
        if (ok) Used = true;
        else _wrong++;
        return ok;
    }

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>A paired phone. Only a fingerprint of its key is kept, never the key itself.</summary>
public sealed record PairedDevice(string Id, string Name, string KeyHash, DateTime Paired, DateTime? LastSeen);

/// <summary>The paired phones, saved in remote-devices.json.</summary>
public sealed class DeviceStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string? _path;
    private readonly Lock _lock = new();
    private List<PairedDevice> _devices = [];

    public DeviceStore(string? path)
    {
        _path = path;
        if (path is null || !File.Exists(path)) return;
        try
        {
            _devices = JsonSerializer.Deserialize<List<PairedDevice>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException) { }
    }

    public IReadOnlyList<PairedDevice> All
    {
        get { lock (_lock) return _devices.ToList(); }
    }

    public event EventHandler? Changed;

    /// <summary>Pairs a new phone and returns its key (stored only on the phone, in a cookie).</summary>
    public (PairedDevice Device, string Key) Add(string name, DateTime now)
    {
        string key = PairingCode.Base64Url(RandomNumberGenerator.GetBytes(32));
        var device = new PairedDevice(PairingCode.Base64Url(RandomNumberGenerator.GetBytes(6)), name, Hash(key), now, now);
        lock (_lock)
        {
            _devices.Add(device);
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return (device, key);
    }

    /// <summary>The paired phone with this key, or null. Updates when it was last seen (saved at most every 10 minutes).</summary>
    public PairedDevice? Find(string? key, DateTime now)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 100) return null;
        string hash = Hash(key);
        lock (_lock)
        {
            int i = _devices.FindIndex(d => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(d.KeyHash), Encoding.ASCII.GetBytes(hash)));
            if (i < 0) return null;
            var d = _devices[i];
            if (d.LastSeen is not { } seen || now - seen > TimeSpan.FromMinutes(10))
            {
                _devices[i] = d = d with { LastSeen = now };
                Save();
            }
            return d;
        }
    }

    public void Remove(string id)
    {
        lock (_lock)
        {
            if (_devices.RemoveAll(d => d.Id == id) == 0) return;
            Save();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_devices, Json));
        }
        catch (IOException) { }
    }

    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>"iPhone", "Android phone (Pixel 8)", "iPad", or "Phone": a friendly name from the browser's description.</summary>
    public static string NameFrom(string? userAgent)
    {
        string ua = userAgent ?? "";
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase)) return "iPhone";
        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase)) return "iPad";
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
        {
            // "Linux; Android 14; Pixel 8 Build/…" → the model part (Chrome now often says just "K").
            var m = System.Text.RegularExpressions.Regex.Match(ua, @"Android [\d.]+; ([^;)]+?)(?: Build/[^;)]*)?[;)]");
            string model = m.Success ? m.Groups[1].Value.Trim() : "";
            return model.Length > 1 ? $"Android phone ({model})" : "Android phone";
        }
        if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase)) return "Windows PC";
        if (ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase)) return "Mac";
        return "Phone";
    }
}
