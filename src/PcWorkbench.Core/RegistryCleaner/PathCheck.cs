namespace PcWorkbench.Core.RegistryCleaner;

/// <summary>
/// Decides whether a path from the registry is definitely missing. Anything uncertain (relative paths, removable or
/// network drives, drives that aren't there) counts as "not missing", so it's never flagged.
/// </summary>
public static class PathCheck
{
    private static readonly string System32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
    private static readonly string SysWow64 = Environment.GetFolderPath(Environment.SpecialFolder.SystemX86);

    public static bool IsDefinitelyMissing(string? path, Func<string, bool>? exists = null, Func<string, bool>? isFixedDrive = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string p = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (p.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(p) || p.StartsWith(@"\\")) return false;

        isFixedDrive ??= DefaultIsFixedDrive;
        if (!isFixedDrive(Path.GetPathRoot(p)!)) return false;

        exists ??= e => File.Exists(e) || Directory.Exists(e);
        if (exists(p)) return false;
        // 32-bit entries often say System32 but mean SysWOW64 (and vice versa); "Sysnative" is the 64-bit alias.
        if (p.StartsWith(System32, StringComparison.OrdinalIgnoreCase) && exists(SysWow64 + p[System32.Length..])) return false;
        if (p.StartsWith(SysWow64, StringComparison.OrdinalIgnoreCase) && exists(System32 + p[SysWow64.Length..])) return false;
        if (p.Contains(@"\Sysnative\", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static bool DefaultIsFixedDrive(string root)
    {
        try
        {
            var d = new DriveInfo(root);
            return d.DriveType == DriveType.Fixed && d.IsReady;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
