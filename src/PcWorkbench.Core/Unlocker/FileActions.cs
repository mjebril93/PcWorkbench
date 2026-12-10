using System.Runtime.InteropServices;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.Core.Unlocker;

public static class FileActions
{
    /// <summary>Sends a file or folder to the Recycle Bin (undoable). Returns null on success, else a reason.</summary>
    public static string? Recycle(string path)
    {
        var op = new ShFileOpStruct
        {
            wFunc = FoDelete,
            pFrom = path + "\0\0",
            fFlags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent,
        };
        int rc = SHFileOperation(ref op);
        if (rc == 0 && !op.fAnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path)) return null;
        return rc == 0 ? "Windows didn't remove it. Something may still have it open." : $"Windows couldn't delete it (error 0x{rc:X}). Something may still have it open.";
    }

    /// <summary>
    /// Schedules deletion for the next restart (Windows does it before programs start). Folders: contents first.
    /// Needs admin. Returns null on success.
    /// </summary>
    public static string? DeleteAtRestart(string path)
    {
        if (!Elevation.IsElevated) return "Scheduling a delete at restart needs administrator rights.";
        try
        {
            if (Directory.Exists(path))
            {
                // Files first, then folders deepest-first, so each folder is empty when its turn comes.
                foreach (var f in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true }))
                    Schedule(f);
                foreach (var d in Directory.EnumerateDirectories(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true })
                             .OrderByDescending(d => d.Length))
                    Schedule(d);
            }
            Schedule(path);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return $"Couldn't schedule it: {e.Message}";
        }
    }

    private static void Schedule(string p)
    {
        if (!MoveFileEx(p, null, MovefileDelayUntilReboot))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x4, FofNoConfirmation = 0x10, FofAllowUndo = 0x40, FofNoErrorUi = 0x400;
    private const int MovefileDelayUntilReboot = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOpStruct op);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string existing, string? newName, int flags);
}
