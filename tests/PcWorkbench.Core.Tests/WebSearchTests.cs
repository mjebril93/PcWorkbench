using System.Net;
using PcWorkbench.Core.CommandBar;

namespace PcWorkbench.Core.Tests;

/// <summary>Web answers: parsing sample DuckDuckGo and Wikipedia responses. Never goes online.</summary>
public class WebSearchTests
{
    private const string DuckAbstract = """
        {"Abstract":"The Eiffel Tower is a lattice tower in Paris.","AbstractText":"The Eiffel Tower is a lattice tower on the Champ de Mars in Paris, France.",
         "AbstractSource":"Wikipedia","AbstractURL":"https://en.wikipedia.org/wiki/Eiffel_Tower","Heading":"Eiffel Tower","Answer":"","AnswerType":"",
         "Definition":"","RelatedTopics":[
           {"FirstURL":"https://duckduckgo.com/Eiffel_Tower_(Las_Vegas)","Text":"Eiffel Tower (Las Vegas) A half-scale replica on the Strip."},
           {"Name":"Places","Topics":[{"FirstURL":"https://duckduckgo.com/Champ_de_Mars","Text":"Champ de Mars A large public park in Paris."}]}
         ]}
        """;

    private const string DuckEmpty = """{"Abstract":"","AbstractText":"","Heading":"","Answer":"","Definition":"","RelatedTopics":[]}""";

    private const string WikiSearch = """
        {"query":{"search":[
          {"title":"Solid-state drive","snippet":"A <span class=\"searchmatch\">solid-state</span> drive (SSD) stores data &amp; more"},
          {"title":"Hard disk drive","snippet":"A hard disk drive"}
        ]}}
        """;

    private const string WikiSummary = """
        {"type":"standard","title":"Solid-state drive","extract":"A solid-state drive (SSD) is a type of storage device. It uses flash memory.",
         "content_urls":{"desktop":{"page":"https://en.wikipedia.org/wiki/Solid-state_drive"}}}
        """;

    [Theory]
    [InlineData("? how tall is the eiffel tower", "how tall is the eiffel tower")]
    [InlineData("?eiffel tower", "eiffel tower")]
    [InlineData("search cheap ssd 2tb", "cheap ssd 2tb")]
    [InlineData("Search  cheap ssd", "cheap ssd")]
    [InlineData("wiki ryzen", "ryzen")]
    [InlineData("kill chrome", null)]
    [InlineData("google chrome", null)]   // launching Chrome, not a search
    [InlineData("temps", null)]
    [InlineData("searching", null)]   // a word that only starts like "search"
    [InlineData("?", null)]
    [InlineData("search ", null)]
    public void Only_marked_searches_go_online(string typed, string? expected)
    {
        Assert.Equal(expected, WebSearch.Parse(typed));
    }

    [Fact]
    public void Bare_prefix_is_recognised()
    {
        Assert.True(WebSearch.IsBarePrefix("?"));
        Assert.True(WebSearch.IsBarePrefix("search"));
        Assert.False(WebSearch.IsBarePrefix("temps"));
    }

    [Fact]
    public void Search_urls_are_escaped()
    {
        Assert.Equal("https://www.google.com/search?q=cheap%20ssd%202tb%20%26%20more", WebSearch.GoogleUrl("cheap ssd 2tb & more"));
        Assert.Equal("https://duckduckgo.com/?q=c%23", WebSearch.DuckDuckGoUrl("c#"));
    }

    [Fact]
    public void DuckDuckGo_abstract_and_related_topics()
    {
        var r = WebSearch.ParseDuckDuckGo(DuckAbstract);
        Assert.Equal("Eiffel Tower", r.Answer!.Title);
        Assert.StartsWith("The Eiffel Tower is a lattice tower", r.Answer.Text);
        Assert.Equal("Wikipedia", r.Answer.Source);
        Assert.Equal(2, r.Links.Count);   // nested topic groups are flattened
        Assert.Equal("Eiffel Tower (Las Vegas)", r.Links[0].Title);
        Assert.Equal("A half-scale replica on the Strip.", r.Links[0].Snippet);
        Assert.Equal("Champ de Mars", r.Links[1].Title);
    }

    [Fact]
    public void DuckDuckGo_direct_answer_and_empty_and_broken()
    {
        var direct = WebSearch.ParseDuckDuckGo("""{"Heading":"","Answer":"1 mile = 1.609 km","AnswerType":"conversions","RelatedTopics":[]}""");
        Assert.Equal("1 mile = 1.609 km", direct.Answer!.Text);

        Assert.Null(WebSearch.ParseDuckDuckGo(DuckEmpty).Answer);
        Assert.Same(WebResult.Empty, WebSearch.ParseDuckDuckGo("<html>"));
    }

    [Fact]
    public void Wikipedia_search_and_summary()
    {
        var links = WebSearch.ParseWikipediaSearch(WikiSearch);
        Assert.Equal(2, links.Count);
        Assert.Equal("A solid-state drive (SSD) stores data & more", links[0].Snippet);   // HTML removed
        Assert.Equal("https://en.wikipedia.org/wiki/Solid-state_drive", links[0].Url);

        var s = WebSearch.ParseWikipediaSummary(WikiSummary)!;
        Assert.Equal("Solid-state drive", s.Title);
        Assert.Equal("https://en.wikipedia.org/wiki/Solid-state_drive", s.Url);
        Assert.Null(WebSearch.ParseWikipediaSummary("""{"type":"disambiguation","title":"SSD","extract":"SSD may refer to:"}"""));
    }

    [Fact]
    public void Combine_skips_the_answers_own_page_and_caps_links()
    {
        var wiki = WebSearch.ParseWikipediaSearch(WikiSearch);
        var r = WebSearch.Combine(WebSearch.ParseDuckDuckGo(DuckEmpty), wiki, WebSearch.ParseWikipediaSummary(WikiSummary));
        Assert.Equal("Solid-state drive", r.Answer!.Title);
        Assert.Equal(["Hard disk drive"], r.Links.Select(l => l.Title));

        var many = Enumerable.Range(1, 6).Select(i => new WebLink($"T{i}", null, $"https://x/{i}", "Wikipedia")).ToList();
        Assert.Equal(4, WebSearch.Combine(WebResult.Empty, many, null).Links.Count);
    }

    [Fact]
    public void Shorten_keeps_whole_sentences()
    {
        string text = string.Join(" ", Enumerable.Range(1, 30).Select(i => $"Sentence number {i} is here."));
        string s = WebSearch.Shorten(text, 100);
        Assert.True(s.Length <= 100);
        Assert.EndsWith(".", s);
        Assert.Equal("Short.", WebSearch.Shorten("  Short.  "));
    }

    private sealed class FakeHandler(Func<Uri, string?> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!);
            string? body = respond(request.RequestUri!);
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Lookup_falls_back_to_wikipedia_and_caches()
    {
        var handler = new FakeHandler(u => u.Host switch
        {
            "html.duckduckgo.com" => null,   // results page unavailable: falls back to Wikipedia
            "api.duckduckgo.com" => DuckEmpty,
            _ when u.AbsolutePath.Contains("/page/summary/") => WikiSummary,
            _ => WikiSearch,
        });
        using var client = new WebAnswerClient(handler);
        var r = await client.LookupAsync("ssd");
        Assert.Equal("Solid-state drive", r.Answer!.Title);
        Assert.Equal(4, handler.Requests.Count);   // results page, DuckDuckGo, Wikipedia search, then the top article's summary

        await client.LookupAsync(" SSD ");
        Assert.Equal(4, handler.Requests.Count);   // remembered
    }

    [Fact]
    public async Task Lookup_offline_returns_nothing_and_isnt_remembered()
    {
        var handler = new FakeHandler(_ => null);
        using var client = new WebAnswerClient(handler);
        var r = await client.LookupAsync("ssd");
        Assert.Null(r.Answer);
        Assert.Empty(r.Links);
        Assert.Null(client.Cached("ssd"));
    }

    // A made-up page in the layout of DuckDuckGo's plain results page: an ad, a redirect link, a direct link, a repeat.
    private const string ResultsPage = """
        <html><body><div class="serp">
        <div class="result results_links results_links_deep result--ad ">
          <h2 class="result__title"><a rel="nofollow" class="result__a" href="https://duckduckgo.com/y.js?ad_domain=shop.example&amp;u3=x">Buy SSDs now</a></h2>
          <a class="result__snippet" href="https://duckduckgo.com/y.js?ad_domain=shop.example">Ad text</a>
        </div>
        <div class="result results_links results_links_deep web-result ">
          <h2 class="result__title"><a rel="nofollow" class="result__a" href="//duckduckgo.com/l/?uddg=https%3A%2F%2Fwww.example.com%2Fssd%2Dguide&amp;rut=abc">Best <b>SSD</b> guide &amp; prices</a></h2>
          <a class="result__snippet" href="//duckduckgo.com/l/?uddg=x">The <b>best</b> 2TB drives   this year.</a>
        </div>
        <div class="result results_links results_links_deep web-result ">
          <h2 class="result__title"><a rel="nofollow" class="result__a" href="https://forums.example.org/t/123">Which SSD? - Forum</a></h2>
        </div>
        <div class="result results_links results_links_deep web-result ">
          <h2 class="result__title"><a rel="nofollow" class="result__a" href="https://www.example.com/ssd-guide/">Same page again</a></h2>
        </div>
        </div></body></html>
        """;

    [Fact]
    public void Results_page_gives_real_links_without_ads_or_repeats()
    {
        var links = WebSearch.ParseDuckDuckGoHtml(ResultsPage)!;
        Assert.Equal(2, links.Count);
        Assert.Equal(new WebLink("Best SSD guide & prices", "The best 2TB drives this year.", "https://www.example.com/ssd-guide", "example.com"), links[0]);
        Assert.Equal(new WebLink("Which SSD? - Forum", null, "https://forums.example.org/t/123", "forums.example.org"), links[1]);
    }

    [Fact]
    public void Results_page_that_isnt_results_means_fall_back()
    {
        Assert.Null(WebSearch.ParseDuckDuckGoHtml("<html><body>Please complete the anomaly check</body></html>"));
        Assert.Empty(WebSearch.ParseDuckDuckGoHtml("<div class=\"no-results\">No results.</div>")!);
    }

    [Fact]
    public void Real_results_come_before_wikipedia_links()
    {
        var web = WebSearch.ParseDuckDuckGoHtml(ResultsPage);
        var r = WebSearch.Combine(WebResult.Empty, WebSearch.ParseWikipediaSearch(WikiSearch), null, web: web);
        Assert.Equal(["Best SSD guide & prices", "Which SSD? - Forum"], r.Links.Select(l => l.Title));
    }

    [Fact]
    public async Task Lookup_uses_the_results_page_and_skips_unrelated_wikipedia_summaries()
    {
        var handler = new FakeHandler(u => u.Host switch
        {
            "html.duckduckgo.com" => ResultsPage,
            "api.duckduckgo.com" => DuckEmpty,
            _ when u.AbsolutePath.Contains("/page/summary/") => WikiSummary,
            _ => WikiSearch,
        });
        using var client = new WebAnswerClient(handler);
        var r = await client.LookupAsync("cheap ssd");
        Assert.Null(r.Answer);   // the top results aren't the Wikipedia article, so no encyclopedia answer
        Assert.Equal("Best SSD guide & prices", r.Links[0].Title);
        Assert.Equal(3, handler.Requests.Count);
    }
}
