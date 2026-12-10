using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Unlocker;

public enum LockerKind { Unknown, App, Explorer, Service, Critical, Console }

public sealed record FileLocker(int Pid, long CreateTime, string Name, string? ServiceName, LockerKind Kind, string? ImagePath);

public sealed record LockScan(string Path, bool IsFolder, IReadOnlyList<FileLocker> Lockers, int FilesChecked, bool Truncated);

public interface IFileLockFinder
{
    LockScan Find(string path, CancellationToken cancel = default);
}

/// <summary>
/// Asks Windows' Restart Manager which processes have a file open (the API installers use to say "close these apps").
/// For a folder, every file inside it is checked (up to <see cref="MaxFiles"/>), never following junctions.
/// </summary>
public sealed class FileLockFinder(Func<int, string?>? imagePath = null) : IFileLockFinder
{
    public const int MaxFiles = 20_000;

    public LockScan Find(string path, CancellationToken cancel = default)
    {
        path = Path.GetFullPath(path);
        bool isFolder = Directory.Exists(path);
        if (!isFolder && !File.Exists(path)) throw new FileNotFoundException("That file or folder doesn't exist.", path);

        var files = isFolder ? EnumerateFiles(path, cancel, out bool truncated) : [path];
        truncated = isFolder && files.Count >= MaxFiles;

        var lockers = new Dictionary<(int, long), FileLocker>();
        foreach (var chunk in files.Chunk(1000))
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var l in Query(chunk)) lockers.TryAdd((l.Pid, l.CreateTime), l);
        }
        return new LockScan(path, isFolder, lockers.Values.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase).ToList(), files.Count, truncated);
    }

    private static List<string> EnumerateFiles(string root, CancellationToken cancel, out bool truncated)
    {
        var result = new List<string>();
        var stack = new Stack<string>([root]);
        truncated = false;
        while (stack.Count > 0)
        {
            cancel.ThrowIfCancellationRequested();
            string dir = stack.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue; // never follow junctions/symlinks
                    if (entry is DirectoryInfo) stack.Push(entry.FullName);
                    else result.Add(entry.FullName);
                    if (result.Count >= MaxFiles) { truncated = true; return result; }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        }
        return result;
    }

    private List<FileLocker> Query(string[] files)
    {
        var list = new List<FileLocker>();
        int rc = RmStartSession(out uint session, 0, Guid.NewGuid().ToString("N"));
        if (rc != 0) throw new InvalidOperationException($"Restart Manager failed to start (error {rc}).");
        try
        {
            rc = RmRegisterResources(session, (uint)files.Length, files, 0, null, 0, null);
            if (rc != 0) throw new InvalidOperationException($"Restart Manager couldn't check the files (error {rc}).");

            uint needed = 0, count = 0;
            RmProcessInfo[]? infos = null;
            while (true)
            {
                rc = RmGetList(session, out needed, ref count, infos, out _);
                if (rc == 0) break;
                if (rc != ErrorMoreData) throw new InvalidOperationException($"Restart Manager couldn't list programs (error {rc}).");
                infos = new RmProcessInfo[needed];
                count = needed;
            }
            for (int i = 0; i < count && infos is not null; i++)
            {
                var info = infos[i];
                int pid = (int)info.Process.ProcessId;
                long start = ((long)info.Process.StartTimeHigh << 32) | info.Process.StartTimeLow;
                string? service = string.IsNullOrEmpty(info.ServiceShortName) ? null : info.ServiceShortName;
                var kind = info.ApplicationType switch
                {
                    1 => LockerKind.App,          // RmMainWindow
                    2 => LockerKind.App,          // RmOtherWindow
                    3 => LockerKind.Service,      // RmService
                    4 => LockerKind.Explorer,     // RmExplorer
                    5 => LockerKind.Console,      // RmConsole
                    1000 => LockerKind.Critical,  // RmCritical
                    _ => LockerKind.Unknown,
                };
                list.Add(new FileLocker(pid, start, info.AppName, service, kind, imagePath?.Invoke(pid)));
            }
        }
        finally
        {
            RmEndSession(session);
        }
        return list;
    }

    private const int ErrorMoreData = 234;

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess
    {
        public uint ProcessId;
        public uint StartTimeLow;
        public uint StartTimeHigh;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceShortName;
        public int ApplicationType;
        public uint AppStatus;
        public uint TsSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmStartSession(out uint session, int flags, string key);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmEndSession(uint session);

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    private static extern int RmRegisterResources(uint session, uint nFiles, string[] files, uint nApps, RmUniqueProcess[]? apps, uint nServices, string[]? services);

    [DllImport("rstrtmgr.dll")]
    private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[]? infos, out uint rebootReasons);
}
