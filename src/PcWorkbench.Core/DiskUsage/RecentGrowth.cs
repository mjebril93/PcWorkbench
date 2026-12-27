namespace PcWorkbench.Core.DiskUsage;

/// <summary>A folder and how much was added to it lately.</summary>
public sealed record GrownFolder(string Path, string Name, long Added);

/// <summary>
/// Finds which folders got the most new files, from one scan: files that appeared on the drive in the last
/// <see cref="Days"/> days. A folder is named as precisely as makes sense: the game, not "Program Files".
/// </summary>
public static class RecentGrowth
{
    public const int Days = 30;

    public static IReadOnlyList<GrownFolder> Find(FolderNode root, int max = 6, long atLeast = 500L << 20)
    {
        var found = new List<GrownFolder>();
        foreach (var c in root.Children) Collect(c, 1, atLeast, found);
        return found.OrderByDescending(f => f.Added).Take(max).ToList();
    }

    private static void Collect(FolderNode node, int depth, long atLeast, List<GrownFolder> found)
    {
        if (node.AddedSize < atLeast) return;
        var big = node.Children.Where(c => c.AddedSize >= atLeast).ToList();
        // Go deeper only while the big parts inside explain most of it; Windows itself is one thing.
        bool split = depth < 8 && big.Sum(c => c.AddedSize) >= node.AddedSize * 0.8 && !IsOneThing(node);
        if (!split)
        {
            found.Add(new GrownFolder(node.Path, node.Name, node.AddedSize));
            return;
        }
        foreach (var c in big) Collect(c, depth + 1, atLeast, found);
    }

    /// <summary>Folders whose insides mean nothing to people: a game or app folder, and Windows.</summary>
    private static bool IsOneThing(FolderNode node)
    {
        string? parent = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(node.Path));
        return node.Name.Equals("Windows", StringComparison.OrdinalIgnoreCase)
            || parent is not null && (parent.Equals("common", StringComparison.OrdinalIgnoreCase) || parent.Equals("Games", StringComparison.OrdinalIgnoreCase)
                || parent.Equals("Epic Games", StringComparison.OrdinalIgnoreCase) || parent.Equals("XboxGames", StringComparison.OrdinalIgnoreCase));
    }
}
