using PcWorkbench.Core.Common;

namespace PcWorkbench.Core.Games;

/// <summary>How one session compares with the ones before it.</summary>
/// <param name="Lines">What changed, in plain words. Empty when nothing did.</param>
/// <param name="Cause">What else was different, when something was. Only ever a possible cause.</param>
public sealed record GameTrend(IReadOnlyList<string> Lines, string? Cause, bool IsWorse, int ComparedWith)
{
    public string Text => Lines.Count > 0 ? string.Join(" ", Lines) : "About the same as usual.";
}

/// <summary>
/// Compares a session with the same game's earlier ones: the middle value of up to 5 sessions in the 90 days before
/// it. Short sessions are left out (loading and menus skew them), and small differences aren't mentioned.
/// </summary>
public static class GameTrends
{
    public const int Needed = 2;
    private const int Most = 5;
    private static readonly TimeSpan LongEnough = TimeSpan.FromMinutes(10), Within = TimeSpan.FromDays(90);

    /// <summary>Null when there isn't enough to compare with.</summary>
    public static GameTrend? Compare(GameReport now, IEnumerable<GameReport> sameGame)
    {
        if (now.Duration < LongEnough) return null;
        var before = sameGame.Where(r => r.Id != now.Id && r.Start < now.Start && now.Start - r.Start <= Within && r.Duration >= LongEnough)
            .OrderByDescending(r => r.Start).Take(Most).ToList();
        if (before.Count < Needed) return null;

        var lines = new List<string>();
        bool slower = false, hotter = false, harder = false, compared = false;

        if (now.AvgFps is { } fps && Usual(before, r => r.AvgFps) is { } usualFps)
        {
            compared = true;
            double d = fps - usualFps;
            if (Math.Abs(d) >= 5 && Math.Abs(d) >= usualFps * 0.10)
            {
                slower = d < 0;
                lines.Add($"{Math.Abs(d):0} FPS {(d < 0 ? "lower" : "higher")} than usual ({fps:0} instead of {usualFps:0}).");
            }
            else if (now.LowFps is { } low && Usual(before, r => r.LowFps) is { } usualLow && usualLow - low >= 5 && usualLow - low >= usualLow * 0.25)
            {
                slower = true;
                lines.Add($"The slowest moments were slower than usual (1% lows {low:0} FPS instead of {usualLow:0}).");
            }
        }

        double? gpuLoad = Usual(before, r => r.GpuLoadAvg), cpuLoad = Usual(before, r => r.CpuLoadAvg);
        void Heat(string part, double? temp, double? usual, double? load, double? usualLoad)
        {
            if (temp is not { } t || usual is not { } u) return;
            compared = true;
            if (Math.Abs(t - u) < 5) return;
            lines.Add($"The {part} ran {Math.Abs(t - u):0} °C {(t > u ? "hotter" : "cooler")} than usual ({t:0} °C on average).");
            if (t < u) return;
            hotter = true;
            harder |= load - usualLoad >= 10;
        }
        Heat("graphics card", now.GpuTempAvg, Usual(before, r => r.GpuTempAvg), now.GpuLoadAvg, gpuLoad);
        Heat("processor", now.CpuTempAvg, Usual(before, r => r.CpuTempAvg), now.CpuLoadAvg, cpuLoad);
        if (!compared) return null;

        return new GameTrend(lines, lines.Count == 0 ? null : Cause(now, before, slower, hotter, harder), slower || (hotter && !harder), before.Count);
    }

    private static string? Cause(GameReport now, List<GameReport> before, bool slower, bool hotter, bool harder)
    {
        if (slower && now.Throttled && !before.Any(r => r.Throttled)) return "Heat slowed it down this time, which it didn't before.";
        if (slower)
        {
            var busy = now.Background.FirstOrDefault(b => b.Cpu >= 5
                && (Usual(before, r => r.Background.FirstOrDefault(x => x.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase))?.Cpu ?? 0) ?? 0) < b.Cpu / 2);
            if (busy is not null) return $"{GameReportBuilder.AppName(busy.Name)} was using {busy.Cpu:0}% of the processor in the background, more than usual.";
        }
        if (hotter && harder) return "It was working harder than usual, so more heat is normal.";
        if (Changed(now.GraphicsDriver, before.Select(r => r.GraphicsDriver)) is { } driver)
            return $"Possible reason: the graphics driver changed in between ({driver} before, {now.GraphicsDriver} now).";
        if (Changed(now.WindowsBuild, before.Select(r => r.WindowsBuild)) is not null) return "Possible reason: Windows got a big update in between.";
        if (hotter) return "If it keeps happening, check for dust: see Cooling health on the Hardware monitor page.";
        return slower ? "Nothing else PcWorkbench records was different. A game update or changed graphics settings can also do this." : null;
    }

    /// <summary>What most of the earlier sessions had, if that isn't what this one has.</summary>
    private static string? Changed(string? now, IEnumerable<string?> before)
    {
        if (now is null) return null;
        var most = before.OfType<string>().GroupBy(x => x).MaxBy(g => g.Count())?.Key;
        return most == now ? null : most;
    }

    /// <summary>The middle value, when enough sessions have one.</summary>
    private static double? Usual(IEnumerable<GameReport> before, Func<GameReport, double?> value)
    {
        var v = before.Select(value).OfType<double>().Order().ToList();
        return v.Count < Needed ? null : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }
}

/// <summary>What the PC runs on, kept with each report so a later change can be explained.</summary>
public static class GamePc
{
    /// <summary>"NVIDIA 560.94", or null.</summary>
    public static string? GraphicsDriver()
    {
        try
        {
            var cards = Wmi.Query(@"root\cimv2", "SELECT Name, DriverVersion FROM Win32_VideoController",
                m => (Name: m.Str("Name") ?? "", Version: m.Str("DriverVersion"))).Where(c => c.Version is not null).ToList();
            // A separate graphics card is what games use when there's also one in the processor.
            var card = cards.OrderBy(c => c.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ? 0
                : c.Name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Arc", StringComparison.Ordinal) ? 1
                : c.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? 2 : 3).FirstOrDefault();
            return card.Version is null ? null : Friendly(card.Name, card.Version);
        }
        catch (Exception e) when (e is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>NVIDIA's own number is the last five digits of Windows' version: 32.0.15.6094 is driver 560.94.</summary>
    public static string Friendly(string card, string version)
    {
        if (!card.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return (card.Contains("AMD", StringComparison.OrdinalIgnoreCase) || card.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ? "AMD "
                : card.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel " : "") + version;
        string digits = string.Concat(version.Split('.').TakeLast(2).Select((p, i) => i == 1 ? p.PadLeft(4, '0') : p));
        return digits.Length < 5 ? "NVIDIA " + version : $"NVIDIA {digits[^5..^2]}.{digits[^2..]}";
    }

    public static string WindowsBuild => Environment.OSVersion.Version.Build.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>The user's own names and pictures for games, kept by the game's folder or program.</summary>
public static class GameChoices
{
    public static string? For(IReadOnlyDictionary<string, string> choices, InstalledGame game) =>
        choices.FirstOrDefault(c => c.Key.Equals(game.Key, StringComparison.OrdinalIgnoreCase)).Value
        ?? choices.FirstOrDefault(c => !c.Key.EndsWith('\\') && game.Owns(c.Key)).Value;   // chosen before the program's folder was found

    public static string? ForProgram(IReadOnlyDictionary<string, string> choices, string path) =>
        choices.Where(c => c.Key.Equals(path, StringComparison.OrdinalIgnoreCase) || (c.Key.EndsWith('\\') && path.StartsWith(c.Key, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(c => c.Key.Length).FirstOrDefault().Value;   // null when there's no own choice

    /// <summary>A new list with this game's choice changed, or removed when <paramref name="value"/> is null.</summary>
    public static Dictionary<string, string> With(IReadOnlyDictionary<string, string> choices, InstalledGame game, string? value)
    {
        var next = choices.Where(c => !c.Key.Equals(game.Key, StringComparison.OrdinalIgnoreCase) && (c.Key.EndsWith('\\') || !game.Owns(c.Key)))
            .ToDictionary(c => c.Key, c => c.Value);
        if (value is not null) next[game.Key] = value;
        return next;
    }
}
