using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PcWorkbench.Core.CommandBar;

/// <summary>A short answer shown in the command bar, e.g. the first lines of a Wikipedia article.</summary>
public sealed record WebAnswer(string Title, string Text, string Source, string? Url);

/// <summary>A link listed under the answer.</summary>
public sealed record WebLink(string Title, string? Snippet, string Url, string Source);

public sealed record WebResult(WebAnswer? Answer, IReadOnlyList<WebLink> Links)
{
    public static readonly WebResult Empty = new(null, []);
}

/// <summary>
/// Web answers for the command bar. Only text the user marks as a search ("? …" or "search …") is ever sent online,
/// and only to free services that need no key: DuckDuckGo's instant answers and Wikipedia.
/// </summary>
public static partial class WebSearch
{
    private static readonly string[] Prefixes = ["search ", "wiki ", "?"];

    /// <summary>"? eiffel tower" or "search cheap ssd" → the words to search for; null for anything else.</summary>
    public static string? Parse(string text)
    {
        string t = text.TrimStart();
        foreach (var p in Prefixes)
        {
            if (!t.StartsWith(p, StringComparison.OrdinalIgnoreCase)) continue;
            string q = t[p.Length..].Trim();
            return q.Length == 0 ? null : q;
        }
        return null;
    }

    /// <summary>True when the text is a search prefix still waiting for words ("?" or "search").</summary>
    public static bool IsBarePrefix(string text) =>
        Prefixes.Any(p => text.Trim().Equals(p.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string GoogleUrl(string query) => "https://www.google.com/search?q=" + Uri.EscapeDataString(query);
    public static string DuckDuckGoUrl(string query) => "https://duckduckgo.com/?q=" + Uri.EscapeDataString(query);

    public static string DuckDuckGoApi(string query) =>
        "https://api.duckduckgo.com/?q=" + Uri.EscapeDataString(query) + "&format=json&no_html=1&skip_disambig=1&no_redirect=1";

    public static string WikipediaSearchApi(string query) =>
        "https://en.wikipedia.org/w/api.php?action=query&list=search&srlimit=4&format=json&srsearch=" + Uri.EscapeDataString(query);

    public static string WikipediaSummaryApi(string title) =>
        "https://en.wikipedia.org/api/rest_v1/page/summary/" + Uri.EscapeDataString(title.Replace(' ', '_'));

    public static string WikipediaPage(string title) => "https://en.wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_'));

    // ---- parsing (pure, tested with sample responses)

    /// <summary>DuckDuckGo instant answer: a direct "Answer", an abstract (often from Wikipedia) or a definition, plus related topics.</summary>
    public static WebResult ParseDuckDuckGo(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            string heading = Str(root, "Heading") ?? "";
            WebAnswer? answer = null;
            if (Str(root, "Answer") is { } direct && Str(root, "AnswerType") is not "calc")
                answer = new WebAnswer(heading.Length > 0 ? heading : "Answer", direct, "DuckDuckGo", null);
            else if (Str(root, "AbstractText") is { } abs)
                answer = new WebAnswer(heading, abs, Str(root, "AbstractSource") ?? "DuckDuckGo", Str(root, "AbstractURL"));
            else if (Str(root, "Definition") is { } def)
                answer = new WebAnswer(heading.Length > 0 ? heading : "Definition", def, Str(root, "DefinitionSource") ?? "DuckDuckGo", Str(root, "DefinitionURL"));

            var links = new List<WebLink>();
            if (root.TryGetProperty("RelatedTopics", out var topics) && topics.ValueKind == JsonValueKind.Array)
                foreach (var t in Flatten(topics))
                    if (Str(t, "Text") is { } text && Str(t, "FirstURL") is { } url)
                    {
                        // "Eiffel Tower (Las Vegas) A half-scale replica…" → title + rest
                        var (title, snippet) = SplitTopic(text, url);
                        links.Add(new WebLink(title, snippet, url, "DuckDuckGo"));
                    }
            return new WebResult(answer, links);
        }
        catch (JsonException) { return WebResult.Empty; }

        static IEnumerable<JsonElement> Flatten(JsonElement arr)
        {
            foreach (var e in arr.EnumerateArray())
            {
                if (e.TryGetProperty("Topics", out var sub) && sub.ValueKind == JsonValueKind.Array)
                    foreach (var s in Flatten(sub)) yield return s;
                else yield return e;
            }
        }
    }

    /// <summary>DuckDuckGo topic text starts with the page name (the last part of its URL); split it off as the title.</summary>
    private static (string Title, string? Snippet) SplitTopic(string text, string url)
    {
        string name = WebUtility.UrlDecode(url.TrimEnd('/').Split('/')[^1]).Replace('_', ' ');
        if (name.Length > 0 && text.StartsWith(name, StringComparison.OrdinalIgnoreCase))
        {
            string rest = text[name.Length..].Trim(' ', '-', '—', ',');
            return (text[..name.Length], rest.Length > 0 ? rest : null);
        }
        return (text, null);
    }

    /// <summary>Wikipedia search: the matching article titles with a plain-text snippet.</summary>
    public static IReadOnlyList<WebLink> ParseWikipediaSearch(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("search", out var arr)) return [];
            return arr.EnumerateArray()
                .Where(e => Str(e, "title") is not null)
                .Select(e => new WebLink(Str(e, "title")!, Str(e, "snippet") is { } s ? StripHtml(s) : null, WikipediaPage(Str(e, "title")!), "Wikipedia"))
                .ToList();
        }
        catch (JsonException) { return []; }
    }

    /// <summary>Wikipedia page summary: the article's opening paragraph. Disambiguation pages aren't answers.</summary>
    public static WebAnswer? ParseWikipediaSummary(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (Str(root, "type") is "disambiguation" or "no-extract") return null;
            if (Str(root, "extract") is not { } text || Str(root, "title") is not { } title) return null;
            string? url = root.TryGetProperty("content_urls", out var cu) && cu.TryGetProperty("desktop", out var d) ? Str(d, "page") : WikipediaPage(title);
            return new WebAnswer(title, text, "Wikipedia", url);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The answer and up to <paramref name="maxLinks"/> links: DuckDuckGo's answer if it has one, otherwise the top
    /// Wikipedia article's summary; links from Wikipedia search first, then DuckDuckGo topics, without repeating the
    /// answer's own page.
    /// </summary>
    public static WebResult Combine(WebResult duck, IReadOnlyList<WebLink> wikiSearch, WebAnswer? wikiSummary, int maxLinks = 3)
    {
        var answer = duck.Answer ?? wikiSummary;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (answer?.Url is { } au) seen.Add(Normalize(au));
        if (answer is not null) seen.Add("t:" + answer.Title);
        var links = new List<WebLink>();
        foreach (var l in wikiSearch.Concat(duck.Links))
        {
            if (links.Count >= maxLinks) break;
            if (!seen.Add(Normalize(l.Url)) || !seen.Add("t:" + l.Title)) continue;
            links.Add(l);
        }
        return new WebResult(answer, links);

        static string Normalize(string url) => WebUtility.UrlDecode(url).Replace("https://", "").Replace("http://", "").TrimEnd('/').Replace(' ', '_');
    }

    /// <summary>Trims a long answer to whole sentences within <paramref name="max"/> characters.</summary>
    public static string Shorten(string text, int max = 320)
    {
        text = Whitespace().Replace(text, " ").Trim();
        if (text.Length <= max) return text;
        int cut = text.LastIndexOf(". ", max, StringComparison.Ordinal);
        return cut > max / 3 ? text[..(cut + 1)] : text[..max].TrimEnd() + "…";
    }

    public static string StripHtml(string html) => WebUtility.HtmlDecode(Whitespace().Replace(Tags().Replace(html, ""), " ")).Trim();

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s.Trim() : null;

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

/// <summary>Fetches web answers with a short timeout, remembering recent ones so retyping a query doesn't fetch again.</summary>
public sealed class WebAnswerClient : IDisposable
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(10);
    private readonly HttpClient _http;
    private readonly Dictionary<string, (DateTime At, WebResult Result)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public WebAnswerClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(6);
        // A plain client name, nothing about the user or PC.
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("PcWorkbench/1.0 (Windows desktop app)");
    }

    public WebResult? Cached(string query)
    {
        lock (_lock)
            return _cache.TryGetValue(query.Trim(), out var c) && DateTime.UtcNow - c.At < CacheFor ? c.Result : null;
    }

    /// <summary>Looks up <paramref name="query"/>. Returns <see cref="WebResult.Empty"/> when offline or nothing matched.</summary>
    public async Task<WebResult> LookupAsync(string query, CancellationToken ct = default)
    {
        query = query.Trim();
        if (Cached(query) is { } hit) return hit;

        var duckTask = Get(WebSearch.DuckDuckGoApi(query), ct);
        var wikiTask = Get(WebSearch.WikipediaSearchApi(query), ct);
        await Task.WhenAll(duckTask, wikiTask);
        var duck = duckTask.Result is { } dj ? WebSearch.ParseDuckDuckGo(dj) : WebResult.Empty;
        var wiki = wikiTask.Result is { } wj ? WebSearch.ParseWikipediaSearch(wj) : [];

        WebAnswer? summary = null;
        if (duck.Answer is null && wiki.Count > 0 && await Get(WebSearch.WikipediaSummaryApi(wiki[0].Title), ct) is { } sj)
            summary = WebSearch.ParseWikipediaSummary(sj);

        var result = WebSearch.Combine(duck, wiki, summary);
        // Don't remember a failed lookup (e.g. offline), so the next try fetches again.
        if (duckTask.Result is not null || wikiTask.Result is not null)
            lock (_lock) _cache[query] = (DateTime.UtcNow, result);
        return result;
    }

    private async Task<string?> Get(string url, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.GetAsync(url, ct);
            return resp.IsSuccessStatusCode ? await resp.Content.ReadAsStringAsync(ct) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    public void Dispose() => _http.Dispose();
}
