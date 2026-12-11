using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PcWorkbench.Core.Connections;

/// <summary>
/// Offline IP-to-country lookup, built into the app. Data: DB-IP "IP to Country Lite" (https://db-ip.com, CC BY 4.0),
/// converted by <see cref="Convert"/> into a small sorted list of range starts. Nothing is looked up online.
/// </summary>
public sealed class IpCountryDb
{
    private const string Magic = "IPCC1";
    private readonly uint[] _v4Starts;
    private readonly ushort[] _v4Codes;
    private readonly ulong[] _v6Starts;   // upper 64 bits of the address
    private readonly ushort[] _v6Codes;

    private IpCountryDb(uint[] v4s, ushort[] v4c, ulong[] v6s, ushort[] v6c)
    {
        _v4Starts = v4s; _v4Codes = v4c; _v6Starts = v6s; _v6Codes = v6c;
    }

    public int RangeCount => _v4Starts.Length + _v6Starts.Length;

    /// <summary>The list built into PcWorkbench.Core (loaded on first use).</summary>
    public static IpCountryDb BuiltIn => _builtIn.Value;
    private static readonly Lazy<IpCountryDb> _builtIn = new(() =>
    {
        using var s = typeof(IpCountryDb).Assembly.GetManifestResourceStream("PcWorkbench.Core.Connections.ip-country.bin.gz");
        return s is null ? new IpCountryDb([], [], [], []) : Load(s);
    });

    /// <summary>Two-letter country code ("FR"), or null for private, unknown or reserved addresses.</summary>
    public string? Lookup(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        byte[] b = ip.GetAddressBytes();
        ushort code;
        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            int i = FindLast(_v4Starts, BinaryPrimitives.ReadUInt32BigEndian(b));
            if (i < 0) return null;
            code = _v4Codes[i];
        }
        else if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            int i = FindLast(_v6Starts, BinaryPrimitives.ReadUInt64BigEndian(b));
            if (i < 0) return null;
            code = _v6Codes[i];
        }
        else return null;
        if (code == 0) return null;
        string cc = new([(char)(code >> 8), (char)(code & 0xFF)]);
        return cc is "ZZ" or "XX" ? null : cc;
    }

    private static int FindLast<T>(T[] starts, T value) where T : IComparable<T>
    {
        int i = Array.BinarySearch(starts, value);
        return i >= 0 ? i : ~i - 1;
    }

    /// <summary>"FR" → "France". Falls back to the code.</summary>
    public static string CountryName(string code)
    {
        if (code == "EU") return "European Union";
        try { return new RegionInfo(code).EnglishName; }
        catch (ArgumentException) { return code; }
    }

    // ---- file format: "IPCC1", v4 count, (uint32 start, 2-char code)…, v6 count, (uint64 start, 2-char code)…, all gzipped

    public static IpCountryDb Load(Stream gz)
    {
        using var unzip = new GZipStream(gz, CompressionMode.Decompress);
        using var r = new BinaryReader(unzip, Encoding.ASCII);
        if (Encoding.ASCII.GetString(r.ReadBytes(Magic.Length)) != Magic) throw new InvalidDataException("Not an IP country list");
        int n4 = r.ReadInt32();
        var v4s = new uint[n4]; var v4c = new ushort[n4];
        for (int i = 0; i < n4; i++) { v4s[i] = r.ReadUInt32(); v4c[i] = r.ReadUInt16(); }
        int n6 = r.ReadInt32();
        var v6s = new ulong[n6]; var v6c = new ushort[n6];
        for (int i = 0; i < n6; i++) { v6s[i] = r.ReadUInt64(); v6c[i] = r.ReadUInt16(); }
        return new IpCountryDb(v4s, v4c, v6s, v6c);
    }

    /// <summary>
    /// Converts DB-IP's CSV ("start,end,CC" per line) into the built-in format. Gaps between ranges become "unknown",
    /// neighbouring ranges of the same country are merged, and IPv6 is kept to /64 precision.
    /// </summary>
    public static void Convert(TextReader csv, Stream output)
    {
        var v4 = new List<(uint Start, ushort Code)>();
        var v6 = new List<(ulong Start, ushort Code)>();
        uint? v4Next = 0; ulong? v6Next = 0;
        string? line;
        while ((line = csv.ReadLine()) is not null)
        {
            var parts = line.Split(',');
            if (parts.Length < 3 || !IPAddress.TryParse(parts[0].Trim('"'), out var start) || !IPAddress.TryParse(parts[1].Trim('"'), out var end)) continue;
            string cc = parts[2].Trim('"', ' ').ToUpperInvariant();
            ushort code = cc.Length == 2 ? (ushort)((cc[0] << 8) | cc[1]) : (ushort)0;
            if (start.AddressFamily == AddressFamily.InterNetwork)
            {
                uint s = BinaryPrimitives.ReadUInt32BigEndian(start.GetAddressBytes());
                uint e = BinaryPrimitives.ReadUInt32BigEndian(end.GetAddressBytes());
                if (v4Next is { } gap && s > gap) Add(v4, gap, 0);
                Add(v4, s, code);
                v4Next = e == uint.MaxValue ? null : e + 1;
            }
            else
            {
                ulong s = BinaryPrimitives.ReadUInt64BigEndian(start.GetAddressBytes());
                ulong e = BinaryPrimitives.ReadUInt64BigEndian(end.GetAddressBytes());
                if (v6Next is { } gap && s > gap) Add(v6, gap, 0);
                Add(v6, s, code);
                v6Next = e == ulong.MaxValue ? null : e + 1;
            }
        }

        using var gz = new GZipStream(output, CompressionLevel.SmallestSize, leaveOpen: true);
        using var w = new BinaryWriter(gz, Encoding.ASCII);
        w.Write(Encoding.ASCII.GetBytes(Magic));
        w.Write(v4.Count);
        foreach (var (s, c) in v4) { w.Write(s); w.Write(c); }
        w.Write(v6.Count);
        foreach (var (s, c) in v6) { w.Write(s); w.Write(c); }

        static void Add<T>(List<(T Start, ushort Code)> list, T start, ushort code) where T : IEquatable<T>
        {
            if (list.Count > 0 && list[^1].Code == code) return;                 // same country continues
            if (list.Count > 0 && list[^1].Start.Equals(start)) { list[^1] = (start, code); return; }   // finer than /64
            list.Add((start, code));
        }
    }
}
