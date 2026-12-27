namespace PcWorkbench.Core.Health;

public enum SpaceLevel { Ok, Low, Critical }

/// <summary>When a drive counts as nearly full.</summary>
public static class LowSpace
{
    private const long Gb = 1L << 30;

    /// <summary>
    /// Critical: under 5% free or 5 GB. Low: under 10%. Big drives are judged by what's left, so a 4 TB drive with
    /// 300 GB free isn't "nearly full". Tiny partitions (recovery and the like) are never counted.
    /// </summary>
    public static SpaceLevel Level(long free, long total)
    {
        if (total < 16 * Gb) return SpaceLevel.Ok;
        double share = (double)free / total;
        if (free < 5 * Gb || (share < 0.05 && free < 50 * Gb)) return SpaceLevel.Critical;
        return share < 0.10 && free < 100 * Gb ? SpaceLevel.Low : SpaceLevel.Ok;
    }

    /// <summary>
    /// What to remember, and whether to tell the user: once when a drive gets nearly full and once more when it's
    /// almost full. It counts as solved when there's a fifth more room than the limit, so hovering around it stays quiet.
    /// </summary>
    public static (SpaceLevel Told, bool Notify) Next(SpaceLevel told, long free, long total)
    {
        var now = Level(free, total);
        if (now > told) return (now, true);
        return Level((long)(free / 1.2), total) == SpaceLevel.Ok ? (SpaceLevel.Ok, false) : (told, false);
    }
}
