using System.Net;
using PcWorkbench.Core.Connections;

namespace PcWorkbench.Core.Tests;

/// <summary>Who's my PC talking to: country lookup, names, grouping and history, on sample data. Changes nothing on the PC.</summary>
public class ConnectionTests
{
    private static IpCountryDb Sample()
    {
        const string csv = """
            0.0.0.0,0.255.255.255,ZZ
            1.0.0.0,1.0.0.255,AU
            1.0.1.0,1.0.3.255,CN
            1.0.4.0,1.0.7.255,AU
            8.8.8.0,8.8.8.255,US
            9.0.0.0,9.255.255.255,US
            ::,1fff:ffff:ffff:ffff:ffff:ffff:ffff:ffff,ZZ
            2001:4860::,2001:4860:ffff:ffff:ffff:ffff:ffff:ffff,US
            2a00:1450::,2a00:1450:ffff:ffff:ffff:ffff:ffff:ffff,IE
            """;
        var ms = new MemoryStream();
        IpCountryDb.Convert(new StringReader(csv), ms);
        ms.Position = 0;
        return IpCountryDb.Load(ms);
    }

    [Theory]
    [InlineData("1.0.0.1", "AU")]
    [InlineData("1.0.2.200", "CN")]
    [InlineData("1.0.5.5", "AU")]
    [InlineData("8.8.8.8", "US")]
    [InlineData("9.1.2.3", "US")]
    [InlineData("8.8.9.1", null)]      // gap between listed ranges: unknown, not the previous country
    [InlineData("0.1.2.3", null)]      // ZZ = reserved
    [InlineData("2001:4860:4860::8888", "US")]
    [InlineData("2a00:1450:4001:80b::200e", "IE")]
    [InlineData("::ffff:8.8.8.8", "US")]   // IPv4 written as IPv6
    public void Sample_list_lookups(string ip, string? expected)
    {
        Assert.Equal(expected, Sample().Lookup(IPAddress.Parse(ip)));
    }

    [Fact]
    public void Neighbouring_ranges_of_one_country_are_merged()
    {
        var ms = new MemoryStream();
        IpCountryDb.Convert(new StringReader("1.0.0.0,1.0.0.255,AU\n1.0.1.0,1.0.1.255,AU\n1.0.2.0,1.0.2.255,NZ\n"), ms);
        ms.Position = 0;
        var db = IpCountryDb.Load(ms);
        Assert.Equal(3, db.RangeCount);   // gap before 1.0.0.0, AU (two rows merged), NZ
        Assert.Equal("AU", db.Lookup(IPAddress.Parse("1.0.1.9")));
    }

    [Fact]
    public void Built_in_list_loads_and_knows_big_public_addresses()
    {
        var db = IpCountryDb.BuiltIn;
        Assert.True(db.RangeCount > 100_000);
        Assert.NotNull(db.Lookup(IPAddress.Parse("8.8.8.8")));
        Assert.NotNull(db.Lookup(IPAddress.Parse("2001:4860:4860::8888")));
        Assert.Null(db.Lookup(IPAddress.Parse("192.168.1.1")));   // home network addresses have no country
    }

    [Fact]
    public void Country_names()
    {
        Assert.Equal("France", IpCountryDb.CountryName("FR"));
        Assert.Equal("United States", IpCountryDb.CountryName("US"));
        Assert.Equal("European Union", IpCountryDb.CountryName("EU"));
    }

    [Theory]
    [InlineData("192.168.1.10", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("100.100.1.1", true)]   // carrier-grade NAT
    [InlineData("239.255.255.250", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2606:4700::1111", false)]
    public void Local_addresses(string ip, bool local) => Assert.Equal(local, ConnectionTable.IsLocal(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("edge-star-shv-01-fra3.facebook.com", "facebook.com")]
    [InlineData("news.bbc.co.uk", "bbc.co.uk")]
    [InlineData("discord.com", "discord.com")]
    [InlineData("a.b.c.cdn.example.com.au", "example.com.au")]
    [InlineData("LB-140-82-112-26-IAD.github.com.", "github.com")]
    public void Main_domain(string host, string expected) => Assert.Equal(expected, HostNames.MainDomain(host));

    [Fact]
    public void Hosting_domains_name_their_owner()
    {
        Assert.Equal("Google", HostNames.Owner("1e100.net"));
        Assert.Null(HostNames.Owner("discord.com"));
        var p = new Place { Key = "d:1e100.net", Domain = "1e100.net", Addresses = [IPAddress.Parse("142.250.1.1")] };
        Assert.Equal("1e100.net (Google)", p.Display);
    }

    [Fact]
    public void Dns_cache_rows_map_addresses_to_the_name_asked_for()
    {
        var rows = new (string?, string?, ushort)[]
        {
            ("discord.com", "162.159.135.232", 1),
            ("www.youtube.com", "youtube-ui.l.google.com", 5),   // CNAME row: not an address
            ("www.youtube.com", "142.250.185.78", 1),
            ("ipv6.example.com.", "2606:4700::6810:84e5", 28),
            ("bad", "not-an-ip", 1),
        };
        var map = HostNames.FromCache(rows).ToDictionary(x => x.Ip, x => x.Name);
        Assert.Equal(3, map.Count);
        Assert.Equal("www.youtube.com", map["142.250.185.78"]);
        Assert.Equal("ipv6.example.com", map["2606:4700::6810:84e5"]);
    }

    // ---- grouping

    private static readonly Dictionary<int, ProcessIdentity> Procs = new()
    {
        [100] = new("Discord.exe", @"C:\Users\Someone\AppData\Local\Discord\Discord.exe"),
        [101] = new("Discord.exe", @"C:\Users\Someone\AppData\Local\Discord\Discord.exe"),
        [200] = new("chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe"),
    };

    private static readonly Dictionary<string, string> Names = new()
    {
        ["162.159.135.232"] = "gateway.discord.gg",
        ["162.159.136.1"] = "cdn.discordapp.com",
        ["142.250.185.78"] = "www.youtube.com",
        ["142.250.185.99"] = "rr3.googlevideo.com",
    };

    private static TcpConnection Conn(int pid, string ip, int port = 443, string state = "Established") =>
        new(pid, new IPEndPoint(IPAddress.Parse("192.168.1.20"), 50000), new IPEndPoint(IPAddress.Parse(ip), port), state);

    private static IReadOnlyList<AppActivity> Build(IEnumerable<TcpConnection> conns, IEnumerable<TrafficTotal>? traffic = null, PlaceHistory? history = null, DateTime? now = null) =>
        ConnectionActivity.Build(conns, traffic ?? [], pid => Procs.GetValueOrDefault(pid),
            ip => Names.GetValueOrDefault(ip.ToString()), ip => ip.ToString().StartsWith("142.") ? "US" : "NL", history, now);

    [Fact]
    public void Connections_group_by_app_and_main_domain()
    {
        var apps = Build(
        [
            Conn(100, "162.159.135.232"), Conn(101, "162.159.135.232"),     // two Discord processes, same server
            Conn(100, "162.159.136.1"),
            Conn(200, "142.250.185.78"), Conn(200, "142.250.185.99"),
            Conn(200, "192.168.1.1", 80),                                   // the router
            Conn(200, "0.0.0.0", 0, "Listen"),                              // listening, not talking
            Conn(200, "127.0.0.1", 9222),                                   // talking to itself
            Conn(4, "8.8.8.8"),                                             // Windows' System process
        ]);
        Assert.Equal(2, apps.Count);
        var discord = apps.Single(a => a.Name == "Discord.exe");
        Assert.Equal([100, 101], discord.Pids);
        Assert.Equal(["discord.gg", "discordapp.com"], discord.Places.Select(p => p.Domain).Order());
        Assert.Equal(2, discord.Places.Single(p => p.Domain == "discord.gg").Connections);

        var chrome = apps.Single(a => a.Name == "chrome.exe");
        Assert.Equal(3, chrome.Places.Count);   // youtube.com, googlevideo.com, home network
        Assert.Equal("Your home network", chrome.Places.Single(p => p.IsLocal).Display);
        Assert.Null(chrome.Places.Single(p => p.IsLocal).Country);
        Assert.Equal("United States", chrome.Places.First(p => p.Domain == "youtube.com").Country);
    }

    [Fact]
    public void Traffic_adds_amounts_and_places_without_an_open_connection()
    {
        var apps = Build(
            [Conn(200, "142.250.185.78")],
            [
                new TrafficTotal(200, IPAddress.Parse("142.250.185.78"), 1000, 50_000),
                new TrafficTotal(200, IPAddress.Parse("142.250.185.99"), 10, 9_000_000),   // UDP video: no TCP connection
                new TrafficTotal(999, IPAddress.Parse("203.0.113.7"), 5, 5),                // process already ended
            ]);
        var chrome = apps.Single(a => a.Name == "chrome.exe");
        Assert.Equal(1010, chrome.Sent);
        Assert.Equal(9_050_000, chrome.Received);
        Assert.Equal("googlevideo.com", chrome.Places[0].Domain);   // biggest first
        Assert.Equal(0, chrome.Places[0].Connections);
        Assert.Equal(chrome, apps[0]);                               // busiest app first
        Assert.Contains(apps, a => a.Name == "Process 999 (ended)" && a.Places[0].Display == "203.0.113.7");
    }

    [Fact]
    public void Traffic_counter_adds_up_and_resets()
    {
        var c = new TrafficCounter();
        var ip = IPAddress.Parse("8.8.8.8");
        c.Add(1, ip, sent: true, 100);
        c.Add(1, IPAddress.Parse("::ffff:8.8.8.8"), sent: false, 50);
        c.Add(1, ip, sent: true, 0);
        var t = Assert.Single(c.Snapshot());
        Assert.Equal((100L, 50L), (t.Sent, t.Received));
        c.Reset();
        Assert.Empty(c.Snapshot());
    }

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData(16909060, "4.3.2.1")]   // a number in memory order (little-endian) is the address bytes in order
    public void Trace_addresses_in_any_form(object value, string expected)
    {
        Assert.Equal(expected, TrafficMonitor.ToAddress(value)!.ToString());
    }

    // ---- "New" places

    [Fact]
    public void New_places_are_tagged_after_an_apps_first_hour_for_a_day()
    {
        string file = Path.Combine(Path.GetTempPath(), "pcwb-places-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var t0 = new DateTime(2026, 12, 1, 10, 0, 0);
            var h = new PlaceHistory(file);
            Assert.False(h.See("discord", "discord.gg", t0));                 // first time the app is seen: baseline
            Assert.False(h.See("discord", "discordapp.com", t0.AddMinutes(20))); // still settling in
            Assert.True(h.See("discord", "evil.example", t0.AddDays(3)));     // a new place later on
            Assert.True(h.See("discord", "evil.example", t0.AddDays(3).AddHours(5)));
            Assert.False(h.See("discord", "evil.example", t0.AddDays(5)));    // only "New" for a day
            Assert.False(h.See("discord", "discord.gg", t0.AddDays(3)));
            h.Save();

            var again = new PlaceHistory(file);
            Assert.False(again.See("discord", "DISCORD.GG", t0.AddDays(6)));  // remembered, any case
            Assert.True(again.See("discord", "another.example", t0.AddDays(6)));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Grouping_marks_new_places_from_history()
    {
        var t0 = new DateTime(2026, 12, 1, 10, 0, 0);
        var h = new PlaceHistory(null);
        Build([Conn(100, "162.159.135.232")], history: h, now: t0);
        var later = Build([Conn(100, "162.159.135.232"), Conn(100, "162.159.136.1")], history: h, now: t0.AddDays(2));
        var discord = Assert.Single(later);
        Assert.True(discord.HasNew);
        Assert.Equal("discordapp.com", discord.Places[0].Domain);   // new places first
        Assert.True(discord.Places[0].IsNew);
        Assert.False(discord.Places[1].IsNew);
    }

    // ---- firewall (rule naming and refusals only; nothing is added to the real firewall)

    [Fact]
    public void Firewall_rule_names_and_refusals()
    {
        string a = FirewallBlocker.RuleName(@"C:\Games\A\game.exe");
        string b = FirewallBlocker.RuleName(@"C:\Games\B\game.exe");
        Assert.StartsWith("PcWorkbench: block game.exe (", a);
        Assert.NotEqual(a, b);
        Assert.Equal(a, FirewallBlocker.RuleName(@"c:\games\a\GAME.EXE"));

        Assert.NotNull(FirewallBlocker.WhyNot(@"C:\Windows\System32\svchost.exe", @"C:\Windows", @"C:\Tools\PcWorkbench.exe"));
        Assert.NotNull(FirewallBlocker.WhyNot(@"C:\Tools\PcWorkbench.exe", @"C:\Windows", @"C:\Tools\PcWorkbench.exe"));
        Assert.NotNull(FirewallBlocker.WhyNot(null, @"C:\Windows", null));
        Assert.Null(FirewallBlocker.WhyNot(@"C:\Program Files\Steam\steam.exe", @"C:\Windows", @"C:\Tools\PcWorkbench.exe"));
        Assert.Null(FirewallBlocker.WhyNot(@"C:\WindowsApps2\x.exe", @"C:\Windows", null));   // only the Windows folder itself
    }
}
