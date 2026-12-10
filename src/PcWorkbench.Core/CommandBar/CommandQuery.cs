namespace PcWorkbench.Core.CommandBar;

public enum Verb { None, Kill, Open, Unlock, Disk, StartService, StopService, RestartService, Uninstall }

/// <summary>"kill chrome" → (Kill, "chrome"). Text with no known verb comes back as (None, whole text).</summary>
public sealed record CommandQuery(Verb Verb, string Argument, string Text)
{
    private static readonly (string[] Words, Verb Verb)[] Verbs =
    [
        (["kill", "end", "close", "terminate"], Verb.Kill),
        (["unlock", "who locks", "what locks"], Verb.Unlock),
        (["disk usage", "analyze", "analyse", "size of"], Verb.Disk),
        (["start service", "start"], Verb.StartService),
        (["stop service", "stop"], Verb.StopService),
        (["restart service"], Verb.RestartService),
        (["uninstall", "remove app"], Verb.Uninstall),
        (["open", "go to", "goto", "show", "launch", "run"], Verb.Open),
    ];

    public static CommandQuery Parse(string text)
    {
        string t = text.Trim();
        foreach (var (words, verb) in Verbs)
            foreach (var w in words.OrderByDescending(w => w.Length))
                if (t.Length > w.Length && t.StartsWith(w + " ", StringComparison.OrdinalIgnoreCase))
                    return new CommandQuery(verb, Unquote(t[(w.Length + 1)..].Trim()), t);
        return new CommandQuery(Verb.None, t, t);
    }

    private static string Unquote(string s) => s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;
}
