namespace PcWorkbench.Core.Cleaner;

/// <summary>
/// One folder (or set of files) that may be cleaned. Only files inside <see cref="Root"/> are ever touched.
/// </summary>
/// <param name="Root">Absolute folder. Nothing outside it is deleted.</param>
/// <param name="SearchPattern">File name pattern, e.g. "*" or "thumbcache_*.db".</param>
/// <param name="Recursive">Include sub-folders (never through junctions or symlinks).</param>
/// <param name="MinAge">Files modified more recently than this are left alone (they may still be in use).</param>
public sealed record JunkTarget(string Root, string SearchPattern = "*", bool Recursive = true, TimeSpan MinAge = default);

public enum JunkGroup { Windows, System, Browsers, Apps }

public enum JunkKind
{
    /// <summary>Plain files under <see cref="JunkCategory.Targets"/>.</summary>
    Files,
    /// <summary>The Recycle Bin, handled through the shell API.</summary>
    RecycleBin,
}

public sealed record JunkCategory(
    string Id,
    string Name,
    string Description,
    JunkGroup Group,
    IReadOnlyList<JunkTarget> Targets,
    bool RequiresAdmin = false,
    bool SelectedByDefault = true,
    JunkKind Kind = JunkKind.Files,
    /// <summary>If one of these processes runs, many files will be locked: warn the user.</summary>
    IReadOnlyList<string>? BlockingProcesses = null,
    string? BlockingAppName = null,
    /// <summary>Leftovers the chosen age applies to. Caches and the Recycle Bin are emptied completely instead.</summary>
    bool UsesAge = false)
{
    /// <summary>Only files at least this old; a target's own minimum still counts. Unchanged when the age doesn't apply.</summary>
    public JunkCategory OlderThan(TimeSpan age) => UsesAge
        ? this with { Targets = Targets.Select(t => t with { MinAge = t.MinAge > age ? t.MinAge : age }).ToList() }
        : this;
}
