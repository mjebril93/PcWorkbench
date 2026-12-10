namespace PcWorkbench.Core.CommandBar;

/// <summary>
/// Small fuzzy matcher for the command bar. Higher score = better; 0 = no match.
/// Exact &gt; prefix &gt; word-start ("dr he" → "Drive health") &gt; initials ("dh") &gt; in-order letters ("drvhl").
/// </summary>
public static class Fuzzy
{
    public static int Score(string query, string candidate)
    {
        query = query.Trim();
        if (query.Length == 0 || candidate.Length == 0) return 0;
        string q = query.ToLowerInvariant(), c = candidate.ToLowerInvariant();

        if (c == q) return 1000;
        if (c.StartsWith(q, StringComparison.Ordinal)) return 900 - Math.Min(c.Length - q.Length, 100);

        var words = Words(c);
        var qWords = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Every query word starts some candidate word, in order.
        if (WordsStartInOrder(qWords, words)) return 800 - Math.Min(c.Length, 100);

        int at = c.IndexOf(q, StringComparison.Ordinal);
        if (at > 0) return 700 - Math.Min(at, 100);

        if (q.Length >= 2 && !q.Contains(' ') && string.Concat(words.Select(w => w[0])).StartsWith(q, StringComparison.Ordinal))
            return 650;

        // All letters in order (ignoring spaces), with a penalty for gaps.
        int ci = 0, gaps = 0, last = -1;
        foreach (char ch in q.Replace(" ", ""))
        {
            int found = c.IndexOf(ch, ci);
            if (found < 0) return 0;
            if (last >= 0 && found > last + 1) gaps++;
            last = found;
            ci = found + 1;
        }
        return q.Length >= 3 ? Math.Max(1, 400 - gaps * 40 - Math.Min(c.Length, 100)) : 0;
    }

    /// <summary>Best score over a name and its aliases (aliases count slightly less).</summary>
    public static int Best(string query, string name, IEnumerable<string> aliases)
    {
        int best = Score(query, name);
        foreach (var a in aliases) best = Math.Max(best, Score(query, a) - 5);
        return best;
    }

    private static List<string> Words(string s) =>
        s.Split([' ', '-', '_', '.', '(', ')', '/', '\\', ':'], StringSplitOptions.RemoveEmptyEntries).ToList();

    private static bool WordsStartInOrder(string[] qWords, List<string> words)
    {
        // A query word matches a word it starts, or the initials of a run of words ("vs" → "Visual Studio").
        int wi = 0;
        foreach (var qw in qWords)
        {
            while (true)
            {
                if (wi >= words.Count) return false;
                if (words[wi].StartsWith(qw, StringComparison.Ordinal)) { wi++; break; }
                if (qw.Length >= 2 && wi + qw.Length <= words.Count
                    && Enumerable.Range(0, qw.Length).All(k => words[wi + k][0] == qw[k])) { wi += qw.Length; break; }
                wi++;
            }
        }
        return true;
    }
}
