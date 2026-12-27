namespace PcWorkbench.Core.DiskUsage;

public sealed class FolderNode(string name, string path)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public long Size { get; internal set; }
    public long FileCount { get; internal set; }
    /// <summary>Folders this scan couldn't read (no permission). Their sizes are missing from the totals.</summary>
    public int Inaccessible { get; internal set; }
    public List<FolderNode> Children { get; } = [];
    public long OwnFilesSize { get; internal set; }
    /// <summary>The part of <see cref="Size"/> in files that appeared here in the last 30 days.</summary>
    public long AddedSize { get; internal set; }
}

public sealed record LargeFile(string Path, long Size, DateTime Modified);

public sealed record FolderScanResult(FolderNode Root, IReadOnlyList<LargeFile> LargestFiles, TimeSpan Elapsed);

public interface IFolderScanner
{
    Task<FolderScanResult> ScanAsync(string root, IProgress<long>? filesScanned = null, CancellationToken ct = default);
}

/// <summary>
/// Measures folder sizes (file lengths, not size-on-disk). Never follows junctions or symlinks, so OneDrive
/// placeholders and links like "C:\Documents and Settings" aren't counted twice. Top-level folders run in parallel.
/// </summary>
public sealed class FolderScanner(int largestFilesToKeep = 100) : IFolderScanner
{
    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    public Task<FolderScanResult> ScanAsync(string root, IProgress<long>? filesScanned = null, CancellationToken ct = default) =>
        Task.Run(() =>
        {
            var started = DateTime.UtcNow;
            var since = started.AddDays(-RecentGrowth.Days);
            var dir = new DirectoryInfo(root);
            var node = new FolderNode(string.IsNullOrEmpty(dir.Name) ? root : dir.Name, dir.FullName);
            var largest = new TopFiles(largestFilesToKeep);
            long counter = 0;

            var topDirs = ScanFilesOf(dir, node, largest, ref counter, filesScanned, since, ct);
            var children = new FolderNode[topDirs.Count];
            Parallel.For(0, topDirs.Count, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, i =>
            {
                children[i] = ScanTree(topDirs[i], largest, ref counter, filesScanned, since, ct);
            });
            foreach (var c in children) Add(node, c);
            Sort(node);

            filesScanned?.Report(Interlocked.Read(ref counter));
            return new FolderScanResult(node, largest.ToList(), DateTime.UtcNow - started);
        }, ct);

    private static FolderNode ScanTree(DirectoryInfo dir, TopFiles largest, ref long counter, IProgress<long>? progress, DateTime since, CancellationToken ct)
    {
        var node = new FolderNode(dir.Name, dir.FullName);
        var subdirs = ScanFilesOf(dir, node, largest, ref counter, progress, since, ct);
        foreach (var sub in subdirs)
            Add(node, ScanTree(sub, largest, ref counter, progress, since, ct));
        return node;
    }

    /// <summary>Adds this folder's own files to <paramref name="node"/> and returns its sub-folders.</summary>
    private static List<DirectoryInfo> ScanFilesOf(DirectoryInfo dir, FolderNode node, TopFiles largest, ref long counter,
        IProgress<long>? progress, DateTime since, CancellationToken ct)
    {
        var subdirs = new List<DirectoryInfo>();
        try
        {
            foreach (var entry in dir.EnumerateFileSystemInfos("*", Options))
            {
                ct.ThrowIfCancellationRequested();
                if (entry is DirectoryInfo d) { subdirs.Add(d); continue; }
                var f = (FileInfo)entry;
                long len = f.Length;
                node.OwnFilesSize += len;
                node.Size += len;
                node.FileCount++;
                if (f.CreationTimeUtc >= since) node.AddedSize += len;
                long n = Interlocked.Increment(ref counter);
                if (n % 5000 == 0) progress?.Report(n);
                largest.Offer(f.FullName, len, f.LastWriteTime);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            node.Inaccessible++;
        }
        return subdirs;
    }

    private static void Add(FolderNode parent, FolderNode child)
    {
        parent.Children.Add(child);
        parent.Size += child.Size;
        parent.FileCount += child.FileCount;
        parent.AddedSize += child.AddedSize;
        parent.Inaccessible += child.Inaccessible;
    }

    private static void Sort(FolderNode node)
    {
        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        foreach (var c in node.Children) Sort(c);
    }

    /// <summary>Thread-safe "keep the N biggest" collector.</summary>
    private sealed class TopFiles(int capacity)
    {
        private readonly PriorityQueue<LargeFile, long> _heap = new();
        private readonly Lock _lock = new();
        private long _threshold;

        public void Offer(string path, long size, DateTime modified)
        {
            if (capacity <= 0 || (size <= Volatile.Read(ref _threshold) && _heap.Count >= capacity)) return;
            lock (_lock)
            {
                if (_heap.Count < capacity) _heap.Enqueue(new LargeFile(path, size, modified), size);
                else if (size > _heap.Peek().Size) _heap.EnqueueDequeue(new LargeFile(path, size, modified), size);
                if (_heap.Count >= capacity) Volatile.Write(ref _threshold, _heap.Peek().Size);
            }
        }

        public List<LargeFile> ToList()
        {
            lock (_lock) return _heap.UnorderedItems.Select(x => x.Element).OrderByDescending(f => f.Size).ToList();
        }
    }
}
