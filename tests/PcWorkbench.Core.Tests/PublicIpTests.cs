using System.Net;
using PcWorkbench.Core.Network;

namespace PcWorkbench.Core.Tests;

/// <summary>The public address lookup, with fake services (nothing goes online).</summary>
public class PublicIpTests
{
    private sealed class Fake(Func<string, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString().TrimEnd('/');
            Asked.Add(url);
            var (code, body) = answer(url);
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Reads_the_first_service_and_remembers_it_for_ten_minutes()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0);
        var fake = new Fake(_ => (HttpStatusCode.OK, "203.0.113.7\n"));
        var ip = new PublicIp(fake, () => now);
        Assert.Equal("203.0.113.7", await ip.GetAsync());
        Assert.Equal("203.0.113.7", await ip.GetAsync());
        Assert.Single(fake.Asked);
        now = now.AddMinutes(11);
        Assert.Null(ip.Cached);
        await ip.GetAsync();
        Assert.Equal(2, fake.Asked.Count);
    }

    [Fact]
    public async Task Falls_back_to_the_second_service()
    {
        var fake = new Fake(url => url.Contains("ipify") ? (HttpStatusCode.ServiceUnavailable, "") : (HttpStatusCode.OK, "198.51.100.20"));
        Assert.Equal("198.51.100.20", await new PublicIp(fake).GetAsync());
        Assert.Equal(["https://api.ipify.org", "https://icanhazip.com"], fake.Asked);
    }

    [Fact]
    public async Task Nonsense_answers_give_nothing()
    {
        var fake = new Fake(_ => (HttpStatusCode.OK, "<html>Captive portal: please sign in</html>"));
        Assert.Null(await new PublicIp(fake).GetAsync());
    }

    [Theory]
    [InlineData(" 203.0.113.7 \n", "203.0.113.7")]
    [InlineData("2001:db8::1", "2001:db8::1")]
    [InlineData("192.168.1.20", null)]
    [InlineData("10.0.0.5", null)]
    [InlineData("100.70.1.1", null)]   // carrier-grade NAT: not the address the internet sees
    [InlineData("127.0.0.1", null)]
    [InlineData("not an ip", null)]
    public void Only_real_public_addresses(string text, string? expected) => Assert.Equal(expected, PublicIp.Clean(text));

    [Theory]
    [InlineData("my ip", true)]
    [InlineData("What's my IP?", true)]
    [InlineData("public ip", true)]
    [InlineData("ip", true)]
    [InlineData("skip", false)]
    [InlineData("ipconfig", false)]
    [InlineData("zip files", false)]
    public void Only_plain_ip_questions_go_online_by_themselves(string query, bool yes) => Assert.Equal(yes, PublicIp.IsAskingFor(query));
}
