using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Cleaner;

public sealed record JunkFile(string Path, long Size, JunkTarget Target);

public sealed record CategoryScan(JunkCategory Category, IReadOnlyList<JunkFile> Files, long TotalBytes, long ItemCount)
{
    public static CategoryScan Empty(JunkCategory c) => new(c, [], 0, 0);
}

public sealed record CleanResult(long FreedBytes, int DeletedFiles, int SkippedFiles);

public interface IJunkScanner
{
    IReadOnlyList<JunkCategory> GetCategories();
    Task<CategoryScan> ScanAsync(JunkCategory category, CancellationToken ct = default);
    Task<CleanResult> CleanAsync(CategoryScan scan, CancellationToken ct = default);
    /// <summary>Name of the app that is running and will lock files in this category, or null.</summary>
    string? GetBlockingApp(JunkCategory category);
}

public sealed class JunkScanner(Func<DateTime>? utcNow = null) : IJunkScanner
{
    private readonly Func<DateTime> _utcNow = utcNow ?? (() => DateTime.UtcNow);
    private IReadOnlyList<JunkCategory>? _categories;

    public IReadOnlyList<JunkCategory> GetCategories() => _categories ??= JunkCatalog.Build();

    public string? GetBlockingApp(JunkCategory category)
    {
        if (category.BlockingProcesses is null) return null;
        foreach (string name in category.BlockingProcesses)
        {
            var procs = Process.GetProcessesByName(name);
            bool running = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            if (running) return category.BlockingAppName ?? name;
        }
        return null;
    }

    public Task<CategoryScan> ScanAsync(JunkCategory category, CancellationToken ct = default) =>
        Task.Run(() => category.Kind == JunkKind.RecycleBin ? ScanRecycleBin(category) : ScanFiles(category, ct), ct);

    public Task<CleanResult> CleanAsync(CategoryScan scan, CancellationToken ct = default) =>
        Task.Run(() => scan.Category.Kind == JunkKind.RecycleBin ? CleanRecycleBin(scan) : CleanFiles(scan, ct), ct);

    private CategoryScan ScanFiles(JunkCategory category, CancellationToken ct)
    {
        var files = new List<JunkFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        DateTime now = _utcNow();
        foreach (var target in category.Targets)
        {
            if (!Directory.Exists(target.Root)) continue;
            var dirInfo = new DirectoryInfo(target.Root);
            if (dirInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // the root itself is a link

            var options = new EnumerationOptions
            {
                RecurseSubdirectories = target.Recursive,
                IgnoreInaccessible = true,
                // Include hidden/system files, but never enter or return junctions/symlinks.
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false,
            };
            IEnumerable<FileInfo> entries;
            try { entries = dirInfo.EnumerateFiles(target.SearchPattern, options); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var f in Safe(entries))
            {
                ct.ThrowIfCancellationRequested();
                if (!IsOldEnough(f, target, now)) continue;
                if (!seen.Add(f.FullName)) continue;
                files.Add(new JunkFile(f.FullName, f.Length, target));
            }
        }
        return new CategoryScan(category, files, files.Sum(f => f.Size), files.Count);
    }

    private CleanResult CleanFiles(CategoryScan scan, CancellationToken ct)
    {
        long freed = 0;
        int deleted = 0, skipped = 0;
        DateTime now = _utcNow();
        foreach (var file in scan.Files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                // Re-check everything at delete time: the disk may have changed since the scan.
                var info = new FileInfo(file.Path);
                if (!info.Exists) continue;
                if (!PathGuard.IsInside(info.FullName, file.Target.Root)
                    || PathGuard.CrossesReparsePoint(info.FullName, file.Target.Root)
                    || !IsOldEnough(info, file.Target, now))
                {
                    skipped++;
                    continue;
                }
                long size = info.Length;
                if (info.IsReadOnly) info.IsReadOnly = false;
                info.Delete();
                freed += size;
                deleted++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skipped++; // in use or protected
            }
        }

        foreach (var target in scan.Category.Targets.Where(t => t.Recursive).DistinctBy(t => t.Root))
            RemoveEmptyFolders(target.Root, target.Root);

        return new CleanResult(freed, deleted, skipped);
    }

    /// <summary>Deletes empty sub-folders bottom-up. Never deletes the root and never descends into links.</summary>
    private static void RemoveEmptyFolders(string dir, string root)
    {
        IEnumerable<string> subdirs;
        try { subdirs = Directory.GetDirectories(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }

        foreach (string sub in subdirs)
        {
            try
            {
                if (new DirectoryInfo(sub).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                RemoveEmptyFolders(sub, root);
                if (PathGuard.IsInside(sub, root) && !Directory.EnumerateFileSystemEntries(sub).Any())
                    Directory.Delete(sub);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool IsOldEnough(FileInfo f, JunkTarget target, DateTime nowUtc) =>
        target.MinAge <= TimeSpan.Zero
        || (nowUtc - f.LastWriteTimeUtc >= target.MinAge && nowUtc - f.CreationTimeUtc >= target.MinAge);

    // Enumeration can throw mid-way (folder deleted, access revoked); stop that target instead of failing the scan.
    private static IEnumerable<FileInfo> Safe(IEnumerable<FileInfo> source)
    {
        using var e = source.GetEnumerator();
        while (true)
        {
            FileInfo current;
            try
            {
                if (!e.MoveNext()) yield break;
                current = e.Current;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
            yield return current;
        }
    }

    // ---- Recycle Bin (shell API) ----

    private static CategoryScan ScanRecycleBin(JunkCategory category)
    {
        var info = new ShQueryRbInfo { Size = Marshal.SizeOf<ShQueryRbInfo>() };
        int hr = SHQueryRecycleBin(null, ref info);
        return hr == 0 ? new CategoryScan(category, [], info.SizeBytes, info.NumItems) : CategoryScan.Empty(category);
    }

    private static CleanResult CleanRecycleBin(CategoryScan scan)
    {
        if (scan.ItemCount == 0) return new CleanResult(0, 0, 0);
        const uint flags = 0x1 | 0x2 | 0x4; // no confirmation, no progress UI, no sound
        int hr = SHEmptyRecycleBin(IntPtr.Zero, null, flags);
        return hr == 0
            ? new CleanResult(scan.TotalBytes, (int)scan.ItemCount, 0)
            : new CleanResult(0, 0, (int)scan.ItemCount);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ShQueryRbInfo
    {
        public int Size;
        public long SizeBytes;
        public long NumItems;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? rootPath, ref ShQueryRbInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, uint flags);
}
