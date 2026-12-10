namespace PcWorkbench.Core.Cleaner;

public static class PathGuard
{
    /// <summary>True if <paramref name="path"/> is strictly inside <paramref name="root"/> (not the root itself).</summary>
    public static bool IsInside(string path, string root)
    {
        string full = Path.GetFullPath(path);
        string r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return full.Length > r.Length && full.StartsWith(r, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True if any folder between <paramref name="root"/> (inclusive) and the file is a junction or symlink, or the
    /// file itself is one. Deleting through a link could remove data that lives somewhere else entirely.
    /// </summary>
    public static bool CrossesReparsePoint(string filePath, string root)
    {
        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var current = new FileInfo(filePath);
        if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;

        var dir = current.Directory;
        while (dir is not null)
        {
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
            if (string.Equals(Path.TrimEndingDirectorySeparator(dir.FullName), rootFull, StringComparison.OrdinalIgnoreCase))
                return false;
            dir = dir.Parent;
        }
        return true; // never reached the root: treat as unsafe
    }
}
