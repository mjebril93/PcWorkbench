using System.Net;
using System.Text;
using PcWorkbench.Core.Remote;

namespace PcWorkbench.Core.Tests;

/// <summary>Phone remote: pairing, who may connect, and request handling, with a fake PC. No network, nothing real happens.</summary>
public class RemoteTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 20, 0, 0);
    private static readonly IPAddress Phone = IPAddress.Parse("192.168.1.42");

    [Theory]
    [InlineData("192.168.1.42", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.20.1.1", true)]
    [InlineData("172.32.1.1", false)]
    [InlineData("127.0.0.1", true)]
    [InlineData("169.254.3.3", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd12::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:4860::8888", false)]
    [InlineData("::ffff:192.168.0.9", true)]
    public void Home_network_only(string ip, bool home) => Assert.Equal(home, HomeNetwork.IsHome(IPAddress.Parse(ip)));

    [Fact]
    public void Pairing_code_is_single_use_and_expires()
    {
        var code = new PairingCode(Now);
        Assert.Matches("^[0-9]{6}$", code.Short);
        Assert.True(code.Long.Length >= 24);
        Assert.True(code.TryUse(code.Short, Now.AddMinutes(1)));
        Assert.False(code.TryUse(code.Short, Now.AddMinutes(1)));   // used up

        var late = new PairingCode(Now);
        Assert.False(late.TryUse(late.Long, Now.AddMinutes(11)));
    }

    [Fact]
    public void Pairing_code_dies_after_five_wrong_tries()
    {
        var code = new PairingCode(Now);
        for (int i = 0; i < PairingCode.MaxWrongTries; i++) Assert.False(code.TryUse("nope", Now));
        Assert.False(code.TryUse(code.Short, Now));
    }

    [Fact]
    public void Devices_keep_only_a_fingerprint_and_can_be_removed()
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "pcwb-remote-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            string file = Path.Combine(dir, "remote-devices.json");
            var store = new DeviceStore(file);
            var (device, key) = store.Add("iPhone", Now);
            Assert.DoesNotContain(key, File.ReadAllText(file));
            var reloaded = new DeviceStore(file);
            Assert.Equal(device.Id, reloaded.Find(key, Now)!.Id);
            Assert.Null(reloaded.Find("wrong", Now));
            reloaded.Remove(device.Id);
            Assert.Null(new DeviceStore(file).Find(key, Now));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)", "iPhone")]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8 Build/AP1A) AppleWebKit", "Android phone (Pixel 8)")]
    [InlineData("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit", "Android phone")]
    [InlineData(null, "Phone")]
    public void Device_names(string? ua, string expected) => Assert.Equal(expected, DeviceStore.NameFrom(ua));

    // ---- request handling

    private sealed class FakePc : IRemoteHost
    {
        public List<string> Ran { get; } = [];
        public List<string> Logged { get; } = [];
        public RemoteStatus Status() => new("MY-PC", "2 h", 45, 10, 40, 5, 50, 90, null, [], [new("1234:133000000000000001", "Steam", 1, 12, 300, true)]);
        public string Run(string action) { Ran.Add(action); return "ok " + action; }
        public string End(IReadOnlyList<(int Pid, long Created)> processes, string name)
        {
            Ran.Add("end " + string.Join(",", processes.Select(p => $"{p.Pid} {p.Created}")));
            return "Ended " + name;
        }
        public void Log(PairedDevice device, string what) => Logged.Add(what);
        public void Paired(PairedDevice device) => Logged.Add("paired " + device.Name);
    }

    private static RemoteRequest Req(string method, string path, string? key = null, string body = "", IPAddress? from = null,
        Dictionary<string, string>? headers = null, Dictionary<string, string>? query = null) =>
        new(method, path, query ?? [], new Dictionary<string, string>(headers ?? [], StringComparer.OrdinalIgnoreCase) { ["Host"] = "192.168.1.10:8765" },
            body, from ?? Phone, key);

    private static readonly Dictionary<string, string> FromPage = new() { ["X-PcWorkbench"] = "1", ["Origin"] = "http://192.168.1.10:8765" };

    private static (RemoteApi Api, FakePc Pc, DeviceStore Devices, PairingCode Code) Setup()
    {
        var devices = new DeviceStore(null);
        var code = new PairingCode(Now);
        var pc = new FakePc();
        return (new RemoteApi(devices, () => code, pc, () => Now), pc, devices, code);
    }

    private static string Body(RemoteResponse r) => Encoding.UTF8.GetString(r.Body);

    [Fact]
    public void Internet_addresses_are_refused_outright()
    {
        var (api, _, _, _) = Setup();
        Assert.Equal(403, api.Handle(Req("GET", "/", from: IPAddress.Parse("8.8.8.8"))).Status);
    }

    [Fact]
    public void Unpaired_phone_sees_the_pairing_page_and_no_data()
    {
        var (api, pc, _, _) = Setup();
        var home = api.Handle(Req("GET", "/"));
        Assert.Contains("Pair this phone", Body(home));
        Assert.DoesNotContain("{{error}}", Body(home));
        Assert.Equal(401, api.Handle(Req("GET", "/api/status")).Status);
        Assert.Equal(401, api.Handle(Req("POST", "/api/action", body: """{"action":"shutdown"}""", headers: FromPage)).Status);
        Assert.Empty(pc.Ran);
    }

    [Fact]
    public void Scanning_the_qr_code_pairs_and_sets_a_key()
    {
        var (api, pc, devices, code) = Setup();
        var r = api.Handle(Req("GET", "/pair", query: new() { ["code"] = code.Long },
            headers: new() { ["User-Agent"] = "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0)" }));
        Assert.Equal(303, r.Status);
        Assert.Equal("/", r.Location);
        Assert.Contains("HttpOnly", r.SetCookie);
        Assert.Contains("SameSite=Strict", r.SetCookie);
        string key = r.SetCookie!.Split(';')[0].Split('=', 2)[1];
        Assert.Equal("iPhone", devices.Find(key, Now)!.Name);
        Assert.Contains("paired iPhone", pc.Logged);
        Assert.Contains("PcWorkbench remote", Body(api.Handle(Req("GET", "/", key))));
    }

    [Fact]
    public void Pair_link_without_a_code_goes_home()
    {
        var (api, _, devices, _) = Setup();
        var r = api.Handle(Req("GET", "/pair"));
        Assert.Equal(303, r.Status);
        Assert.Equal("/", r.Location);
        Assert.Empty(devices.All);
    }

    [Fact]
    public void Typing_a_wrong_code_shows_why()
    {
        var (api, _, devices, _) = Setup();
        var r = api.Handle(Req("POST", "/pair", body: "code=000000x"));
        Assert.Equal(403, r.Status);
        Assert.Contains("didn&#39;t match", Body(r));
        Assert.Empty(devices.All);
    }

    private static string Pair(RemoteApi api, PairingCode code)
    {
        var r = api.Handle(Req("POST", "/pair", body: "code=" + code.Short));
        return r.SetCookie!.Split(';')[0].Split('=', 2)[1];
    }

    [Fact]
    public void Paired_phone_gets_status_and_runs_actions()
    {
        var (api, pc, _, code) = Setup();
        string key = Pair(api, code);
        Assert.Contains("\"pcName\":\"MY-PC\"", Body(api.Handle(Req("GET", "/api/status", key))));
        var r = api.Handle(Req("POST", "/api/action", key, """{"action":"mute"}""", headers: FromPage));
        Assert.Equal(200, r.Status);
        Assert.Equal(["mute"], pc.Ran);
        Assert.Contains("Mute on/off", pc.Logged);
        api.Handle(Req("POST", "/api/end", key, """{"ids":"5:6","name":"Steam"}""", headers: FromPage));
        Assert.Contains("Ended Steam", pc.Logged);
    }

    [Fact]
    public void Ending_a_program_passes_its_exact_start_time()
    {
        var (api, pc, _, code) = Setup();
        string key = Pair(api, code);
        var r = api.Handle(Req("POST", "/api/end", key, """{"ids":"1234:133000000000000001,99:5","name":"Steam"}""", headers: FromPage));
        Assert.Equal(200, r.Status);
        Assert.Equal(["end 1234 133000000000000001,99 5"], pc.Ran);
        Assert.Equal(400, api.Handle(Req("POST", "/api/end", key, """{"ids":"junk"}""", headers: FromPage)).Status);
    }

    [Fact]
    public void Actions_from_other_pages_or_unknown_actions_are_refused()
    {
        var (api, pc, _, code) = Setup();
        string key = Pair(api, code);
        Assert.Equal(403, api.Handle(Req("POST", "/api/action", key, """{"action":"shutdown"}""")).Status);   // no header
        Assert.Equal(403, api.Handle(Req("POST", "/api/action", key, """{"action":"shutdown"}""",
            headers: new() { ["X-PcWorkbench"] = "1", ["Origin"] = "http://evil.example" })).Status);
        Assert.Equal(400, api.Handle(Req("POST", "/api/action", key, """{"action":"format_c"}""", headers: FromPage)).Status);
        Assert.Equal(400, api.Handle(Req("POST", "/api/action", key, "not json", headers: FromPage)).Status);
        Assert.Empty(pc.Ran);
    }

    [Fact]
    public void Phone_can_unpair_itself()
    {
        var (api, _, devices, code) = Setup();
        string key = Pair(api, code);
        var r = api.Handle(Req("POST", "/api/forget", key, "{}", headers: FromPage));
        Assert.Contains("Max-Age=0", r.SetCookie);
        Assert.Empty(devices.All);
        Assert.Equal(401, api.Handle(Req("GET", "/api/status", key)).Status);
    }
}
