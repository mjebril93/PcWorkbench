using System.Text;
using System.Text.RegularExpressions;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.Core.Ask;

[Flags]
public enum AskTopic
{
    None = 0,
    Slowdown = 1, Temperature = 2, Internet = 4, Crashes = 8, Power = 16, Games = 32, Storage = 64, Memory = 128, Overview = 256,
}

/// <summary>The stretch of time a question is about ("last night", "at 3pm", "right now").</summary>
public sealed record AskPeriod(DateTime From, DateTime To, string Label)
{
    public bool IsNow => Label == "right now";
}

/// <summary>Works out what a question is about, so PcWorkbench can gather the right facts for the model.</summary>
public static class AskRouter
{
    private static readonly (AskTopic Topic, string[] Words)[] Keywords =
    [
        (AskTopic.Slowdown, ["slow", "lag", "laggy", "sluggish", "freez", "froze", "busy", "high cpu", "processor", "cpu", "what happened", "hang", "unresponsive", "loud", "noisy", "fan"]),
        (AskTopic.Temperature, ["hot", "temp", "heat", "overheat", "cool", "fan", "dust", "thermal", "°"]),
        (AskTopic.Internet, ["internet", "network", "wifi", "wi-fi", "download", "upload", "bandwidth", "data usage", "using data", "connect", "talking to", "online", "ping", "server"]),
        (AskTopic.Crashes, ["crash", "blue screen", "bsod", "restart", "reboot", "shut down", "shutdown", "turned off", "stop code", "stability"]),
        (AskTopic.Power, ["power", "electric", "energy", "kwh", "watt", "bill", "cost"]),
        (AskTopic.Games, ["game", "gaming", "fps", "frame", "stutter", "throttl", "played"]),
        (AskTopic.Storage, ["disk", "drive", "storage", "space", "ssd", "hdd", "full", "free up"]),
        (AskTopic.Memory, ["ram", "memory"]),
        (AskTopic.Overview, ["how is my pc", "how's my pc", "hows my pc", "is my pc ok", "is my pc okay", "health", "status", "anything wrong", "any problem", "check my pc", "is everything ok"]),
    ];

    private static readonly Regex QuestionStart = new(@"^(why|what|whats|what's|how|when|which|who|where|is|was|did|does|do|are|can|should|has|have)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static AskTopic Topics(string question)
    {
        string q = question.ToLowerInvariant();
        var topics = AskTopic.None;
        foreach (var (topic, words) in Keywords)
            if (words.Any(w => q.Contains(w, StringComparison.Ordinal))) topics |= topic;
        return topics;
    }

    /// <summary>Looks like a question about the PC (worth offering "Ask your PC" in the command bar).</summary>
    public static bool LooksLikeQuestion(string text)
    {
        string t = text.Trim();
        if (t.Length < 8 || t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) return false;
        return QuestionStart.IsMatch(t) || t.EndsWith('?');
    }

    public static AskPeriod Period(string question, DateTime now)
    {
        string q = question.ToLowerInvariant();
        if (TimelineAnalysis.ParseTime(question, now) is { } at)
            return new AskPeriod(at.AddMinutes(-30), at.AddMinutes(30), $"around {at:HH:mm}{(at.Date < now.Date ? " yesterday" : "")}");
        if (q.Contains("last night"))
        {
            var start = now.Date.AddDays(now.Hour < 18 ? -1 : 0).AddHours(18);
            var end = start.AddHours(12);
            return new AskPeriod(start, end < now ? end : now, "last night");
        }
        if (q.Contains("this morning")) return new AskPeriod(now.Date.AddHours(5), Min(now.Date.AddHours(12), now), "this morning");
        if (q.Contains("this afternoon")) return new AskPeriod(now.Date.AddHours(12), Min(now.Date.AddHours(18), now), "this afternoon");
        if (q.Contains("yesterday")) return new AskPeriod(now.Date.AddDays(-1), now.Date, "yesterday");
        if (q.Contains("this week") || q.Contains("lately") || q.Contains("recently") || q.Contains("these days"))
            return new AskPeriod(now.Date.AddDays(-6), now, "the last 7 days");
        if (q.Contains("today")) return new AskPeriod(now.Date, now, "today");
        if (Regex.IsMatch(q, @"\b(now|right now|currently|at the moment|is my|is it|are)\b"))
            return new AskPeriod(now.AddMinutes(-15), now, "right now");
        return new AskPeriod(now.AddHours(-24), now, "the last 24 hours");
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
}

/// <summary>The instructions and facts given to the model, and tidying its answer.</summary>
public static class AskPrompt
{
    public const string System =
        "You are \"Ask your PC\", the assistant inside PcWorkbench, a Windows PC maintenance app. " +
        "Answer the user's question in one to three short sentences, in plain words for someone who isn't technical. " +
        "Use ONLY the facts given below the question; they come from PcWorkbench's own records of this PC. " +
        "The question may assume something the facts show isn't true (for example \"why was it slow\" when nothing slowed it down): " +
        "then say so plainly instead of agreeing, and don't guess a cause. " +
        "If the facts don't answer the question, say you don't know in one sentence. " +
        "Never invent numbers, programs, times or causes. Don't mention 'the facts'; just answer. " +
        "If something needs fixing, say what to do in a few words. " +
        "Only suggest these PcWorkbench pages: Timeline, Crashes, Connections, Power and cost, Game reports, Hardware monitor, " +
        "Processes, Startup apps, Junk cleaner, Disk usage, Drivers. Write plain text: no markdown, no bold, no lists.";

    public static string Build(string question, IReadOnlyList<string> facts)
    {
        var sb = new StringBuilder();
        sb.Append("<|im_start|>system\n").Append(System).Append("<|im_end|>\n");
        sb.Append("<|im_start|>user\nQuestion: ").Append(question.Trim()).Append("\nFacts (now: ")
          .Append(DateTime.Now.ToString("dddd HH:mm", global::System.Globalization.CultureInfo.InvariantCulture)).Append("):\n");
        if (facts.Count == 0) sb.Append("- (PcWorkbench has no records about this)\n");
        foreach (var f in facts) sb.Append("- ").Append(f.Trim()).Append('\n');
        // An empty thinking block asks Qwen to answer directly instead of reasoning out loud first.
        sb.Append("<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n");
        return sb.ToString();
    }

    /// <summary>Removes chat markers and any reasoning the model printed anyway.</summary>
    public static string Clean(string answer)
    {
        string a = Regex.Replace(answer, @"<think>.*?(</think>|$)", "", RegexOptions.Singleline);
        a = a.Replace("<|im_end|>", "").Replace("<|endoftext|>", "").Replace("<|im_start|>", "");
        a = a.Replace("**", "").Replace("__", "");
        return a.Trim();
    }
}
