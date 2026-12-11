using System.Management;
using PcWorkbench.Core.Common;

namespace PcWorkbench.Core.Crashes;

/// <summary>Windows' own 1–10 stability index (the graph in Reliability Monitor), now and a week ago.</summary>
public sealed record StabilityScore(double Now, double? WeekAgo, DateTime Measured)
{
    public string Label => Describe(Now);

    public static string Describe(double v) => v switch
    {
        >= 9 => "Very stable",
        >= 7 => "Mostly stable",
        >= 4 => "Some problems",
        _ => "Unstable",
    };

    /// <summary>"up from 6.2 a week ago", "down from 9.8 a week ago", or null when about the same.</summary>
    public string? Trend => WeekAgo is { } w && Math.Abs(Now - w) >= 0.5
        ? $"{(Now > w ? "up" : "down")} from {w:0.0} a week ago"
        : null;

    /// <summary>Picks the newest value and the one closest to a week before it.</summary>
    public static StabilityScore? From(IEnumerable<(DateTime Time, double Value)> samples)
    {
        var list = samples.OrderByDescending(s => s.Time).ToList();
        if (list.Count == 0) return null;
        var latest = list[0];
        var target = latest.Time.AddDays(-7);
        var old = list.Where(s => s.Time <= latest.Time.AddDays(-6)).OrderBy(s => (s.Time - target).Duration()).FirstOrDefault();
        return new StabilityScore(latest.Value, old.Time == default ? null : old.Value, latest.Time);
    }

    /// <summary>Reads Win32_ReliabilityStabilityMetrics. Null when Windows doesn't collect it (the RAC task is off).</summary>
    public static StabilityScore? Read() =>
        From(Wmi.Query(@"root\cimv2", "SELECT SystemStabilityIndex, TimeGenerated FROM Win32_ReliabilityStabilityMetrics",
                m => (Time: ParseTime(m.Str("TimeGenerated")), Value: m.Get<double>("SystemStabilityIndex") ?? -1))
            .Where(s => s.Time is not null && s.Value >= 0)
            .Select(s => (s.Time!.Value, s.Value)));

    private static DateTime? ParseTime(string? dmtf)
    {
        if (string.IsNullOrEmpty(dmtf)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(dmtf); }
        catch (ArgumentException) { return null; }
    }
}
