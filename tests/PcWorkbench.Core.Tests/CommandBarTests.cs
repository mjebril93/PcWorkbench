using PcWorkbench.Core.CommandBar;

namespace PcWorkbench.Core.Tests;

public class CommandBarTests
{
    [Theory]
    [InlineData("steam", "Steam", "SteamVR")]
    [InlineData("dr he", "Drive health", "Drivers")]
    [InlineData("dh", "Drive health", "Dashboard")]
    [InlineData("vs code", "Visual Studio Code", "Visual Studio Installer")]
    [InlineData("calc", "Calculator", "Local Security Policy")]
    [InlineData("temp", "Temperatures", "Settings")]
    public void Better_match_scores_higher(string query, string better, string worse) =>
        Assert.True(Fuzzy.Score(query, better) > Fuzzy.Score(query, worse), $"{Fuzzy.Score(query, better)} vs {Fuzzy.Score(query, worse)}");

    [Theory]
    [InlineData("xyz", "Steam")]
    [InlineData("zz", "Drive health")]
    [InlineData("", "Steam")]
    public void Unrelated_text_does_not_match(string query, string candidate) => Assert.Equal(0, Fuzzy.Score(query, candidate));

    [Fact]
    public void Aliases_count_but_slightly_less_than_the_name()
    {
        Assert.True(Fuzzy.Best("fans", "Hardware monitor", ["temps", "fans"]) > 0);
        Assert.True(Fuzzy.Best("monitor", "Hardware monitor", []) > Fuzzy.Best("monitor", "Processes", ["task manager"]));
    }

    [Theory]
    [InlineData("kill chrome", Verb.Kill, "chrome")]
    [InlineData("End Task Manager", Verb.Kill, "Task Manager")]
    [InlineData("unlock \"D:\\My files\\a.zip\"", Verb.Unlock, "D:\\My files\\a.zip")]
    [InlineData("stop service spooler", Verb.StopService, "spooler")]
    [InlineData("stop spooler", Verb.StopService, "spooler")]
    [InlineData("restart service bits", Verb.RestartService, "bits")]
    [InlineData("open steam", Verb.Open, "steam")]
    [InlineData("disk usage C:\\Games", Verb.Disk, "C:\\Games")]
    [InlineData("temps", Verb.None, "temps")]
    [InlineData("kill", Verb.None, "kill")]          // verb alone: nothing to act on yet
    [InlineData("killer instinct", Verb.None, "killer instinct")]
    public void Parses_verb_and_argument(string text, Verb verb, string arg)
    {
        var q = CommandQuery.Parse(text);
        Assert.Equal((verb, arg), (q.Verb, q.Argument));
    }

    [Theory]
    [InlineData("2+2", 4)]
    [InlineData("= 2 + 3 * 4", 14)]
    [InlineData("(2+3)*4", 20)]
    [InlineData("2^10", 1024)]
    [InlineData("2^3^2", 512)]
    [InlineData("-3 + 10", 7)]
    [InlineData("1,500 * 2", 3000)]
    [InlineData("12 x 3", 36)]
    [InlineData("10 % 3", 1)]
    [InlineData("7.5 / 2.5", 3)]
    public void Calculates(string text, double expected)
    {
        Assert.True(Calculator.LooksLikeMath(text));
        Assert.Equal(expected, Calculator.Evaluate(text)!.Value, 9);
    }

    [Theory]
    [InlineData("1/0")]
    [InlineData("2 +")]
    [InlineData("(1+2")]
    [InlineData("2 ** 3")]
    public void Bad_math_gives_no_answer(string text) => Assert.Null(Calculator.Evaluate(text));

    [Theory]
    [InlineData("temps")]
    [InlineData("kill chrome")]
    [InlineData("12")]
    [InlineData("C:\\Games")]
    [InlineData("windows 11")]
    public void Ordinary_text_is_not_math(string text) => Assert.False(Calculator.LooksLikeMath(text));

    [Fact]
    public void Formats_results_readably()
    {
        Assert.Equal("1,024", Calculator.Format(1024));
        Assert.Equal("0.3333333333", Calculator.Format(1.0 / 3));
        Assert.Equal("3", Calculator.Format(3.0000000000001));
    }
}
