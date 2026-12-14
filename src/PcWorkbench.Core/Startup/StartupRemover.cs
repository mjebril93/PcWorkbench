using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;

namespace PcWorkbench.Core.Startup;

/// <summary>Everything needed to put a removed startup entry back exactly as it was.</summary>
public sealed class RemovedStartup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime Removed { get; set; }
    public string Name { get; set; } = "";
    public StartupSource Source { get; set; }
    public string Key { get; set; } = "";
    public string Command { get; set; } = "";
    /// <summary>Registry entries: the Run value and its kind (String or ExpandString).</summary>
    public string? RunValue { get; set; }
    public RegistryValueKind RunKind { get; set; } = RegistryValueKind.String;
    /// <summary>Task Manager's on/off flag for the entry, if it had one.</summary>
    public string? ApprovedBase64 { get; set; }
    /// <summary>Startup folder entries: the copy of the shortcut or file, in the backup folder.</summary>
    public string? FileCopy { get; set; }
    /// <summary>Scheduled tasks: the task's full definition.</summary>
    public string? TaskXml { get; set; }
}

/// <summary>
/// Removes startup entries whose program no longer exists (left behind by uninstalled apps), after saving them so
/// they can be restored from the app. Refuses entries whose program is still there.
/// </summary>
public sealed class StartupRemover
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly Func<string, bool> _fileExists;
    private readonly string _userStartup, _commonStartup;

    public StartupRemover(string? backupFolder = null, Func<string, bool>? fileExists = null, string? userStartupFolder = null, string? commonStartupFolder = null)
    {
        BackupFolder = backupFolder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PcWorkbench", "StartupBackups");
        _fileExists = fileExists ?? File.Exists;
        _userStartup = userStartupFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        _commonStartup = commonStartupFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
    }

    public string BackupFolder { get; }
    private string ListFile => Path.Combine(BackupFolder, "removed.json");

    /// <summary>True when the entry's program can't be found, checked again now (not from when the list was read).</summary>
    public bool IsDead(StartupEntry entry)
    {
        string? exe = entry.Source is StartupSource.FolderUser or StartupSource.FolderCommon
            ? FolderTarget(entry)
            : CommandLine.ExtractExecutable(entry.Command);
        return exe is null || !_fileExists(exe);
    }

    private string? FolderTarget(StartupEntry entry)
    {
        string file = Path.Combine(entry.Source == StartupSource.FolderUser ? _userStartup : _commonStartup, entry.Key);
        if (!Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase)) return file;
        return File.Exists(file) && Shortcut.TryResolve(file) is { } link ? link.Target : null;
    }

    public IReadOnlyList<RemovedStartup> Removed()
    {
        try { return File.Exists(ListFile) ? JsonSerializer.Deserialize<List<RemovedStartup>>(File.ReadAllText(ListFile)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    private void Save(IReadOnlyList<RemovedStartup> list)
    {
        Directory.CreateDirectory(BackupFolder);
        string tmp = ListFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
        File.Move(tmp, ListFile, overwrite: true);
    }

    /// <summary>Saves the entry, then removes it. Throws if its program exists after all, or on access problems (nothing is removed then).</summary>
    public RemovedStartup Remove(StartupEntry entry)
    {
        if (!IsDead(entry)) throw new InvalidOperationException($"{entry.Name}'s program is there after all, so it wasn't removed.");
        var r = new RemovedStartup { Removed = DateTime.Now, Name = entry.Name, Source = entry.Source, Key = entry.Key, Command = entry.Command };
        Sentinel.OwnChanges.Record(Sentinel.WatchKind.Startup, Sentinel.SentinelSources.StartupKey(entry));

        switch (entry.Source)
        {
            case StartupSource.RegistryUser or StartupSource.RegistryMachine or StartupSource.RegistryMachine32:
            {
                using var run = OpenRun(entry.Source, writable: true) ?? throw new InvalidOperationException("The startup entry is already gone.");
                r.RunValue = run.GetValue(entry.Key, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string
                    ?? throw new InvalidOperationException("The startup entry is already gone.");
                r.RunKind = run.GetValueKind(entry.Key);
                r.ApprovedBase64 = ReadApproved(entry.Source, entry.Key);
                SaveWith(r);
                run.DeleteValue(entry.Key, throwOnMissingValue: false);
                DeleteApproved(entry.Source, entry.Key);
                break;
            }
            case StartupSource.FolderUser or StartupSource.FolderCommon:
            {
                string file = Path.Combine(entry.Source == StartupSource.FolderUser ? _userStartup : _commonStartup, entry.Key);
                if (!File.Exists(file)) throw new InvalidOperationException("The startup entry is already gone.");
                if (new FileInfo(file).Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidOperationException("This startup entry is a link to somewhere else, so it was left alone.");
                Directory.CreateDirectory(Path.Combine(BackupFolder, "files"));
                r.FileCopy = Path.Combine(BackupFolder, "files", r.Id + "_" + Path.GetFileName(file));
                File.Copy(file, r.FileCopy);
                r.ApprovedBase64 = ReadApproved(entry.Source, entry.Key);
                SaveWith(r);
                File.Delete(file);
                DeleteApproved(entry.Source, entry.Key);
                break;
            }
            case StartupSource.ScheduledTask:
            {
                Sentinel.OwnChanges.Record(Sentinel.WatchKind.Task, entry.Key);
                using var task = TaskService.Instance.GetTask(entry.Key) ?? throw new InvalidOperationException("The task is already gone.");
                r.TaskXml = task.Definition.XmlText;
                SaveWith(r);
                string folder = Path.GetDirectoryName(entry.Key)?.Replace('/', '\\') is { Length: > 0 } f ? f : "\\";
                using var parent = TaskService.Instance.GetFolder(folder) ?? throw new InvalidOperationException("The task's folder is gone.");
                parent.DeleteTask(task.Name, exceptionOnNotExists: false);
                break;
            }
        }
        return r;
    }

    private void SaveWith(RemovedStartup r) => Save([.. Removed().Where(x => x.Id != r.Id), r]);

    /// <summary>Puts a removed entry back exactly as it was, then forgets the backup.</summary>
    public void Restore(RemovedStartup r)
    {
        Sentinel.OwnChanges.Record(Sentinel.WatchKind.Startup, Sentinel.SentinelSources.StartupKey(
            new StartupEntry(r.Name, r.Key, r.Source, r.Command, null, null, true)));
        switch (r.Source)
        {
            case StartupSource.RegistryUser or StartupSource.RegistryMachine or StartupSource.RegistryMachine32:
            {
                using var run = OpenRun(r.Source, writable: true, create: true) ?? throw new UnauthorizedAccessException("Can't open the startup list.");
                run.SetValue(r.Key, r.RunValue ?? r.Command, r.RunKind == RegistryValueKind.ExpandString ? RegistryValueKind.ExpandString : RegistryValueKind.String);
                WriteApproved(r.Source, r.Key, r.ApprovedBase64);
                break;
            }
            case StartupSource.FolderUser or StartupSource.FolderCommon:
            {
                if (r.FileCopy is null || !File.Exists(r.FileCopy)) throw new FileNotFoundException("The saved copy of this entry is missing.");
                string file = Path.Combine(r.Source == StartupSource.FolderUser ? _userStartup : _commonStartup, r.Key);
                File.Copy(r.FileCopy, file, overwrite: false);
                WriteApproved(r.Source, r.Key, r.ApprovedBase64);
                File.Delete(r.FileCopy);
                break;
            }
            case StartupSource.ScheduledTask:
            {
                Sentinel.OwnChanges.Record(Sentinel.WatchKind.Task, r.Key);
                if (r.TaskXml is null) throw new InvalidOperationException("The saved task definition is missing.");
                string folder = Path.GetDirectoryName(r.Key)?.Replace('/', '\\') is { Length: > 0 } f ? f : "\\";
                using var parent = TaskService.Instance.GetFolder(folder) ?? TaskService.Instance.RootFolder.CreateFolder(folder.TrimStart('\\'));
                // Registered from its own saved definition, so it runs as the same account with the same settings as before.
                var definition = TaskService.Instance.NewTask();
                definition.XmlText = r.TaskXml;
                parent.RegisterTaskDefinition(Path.GetFileName(r.Key), definition);
                break;
            }
        }
        Save(Removed().Where(x => x.Id != r.Id).ToList());
    }

    /// <summary>Forgets a backup without restoring it.</summary>
    public void Forget(RemovedStartup r)
    {
        if (r.FileCopy is not null && r.FileCopy.StartsWith(BackupFolder, StringComparison.OrdinalIgnoreCase))
            try { File.Delete(r.FileCopy); } catch (IOException) { }
        Save(Removed().Where(x => x.Id != r.Id).ToList());
    }

    // ---- registry helpers (64-bit view, like StartupManager reads them)

    private static RegistryKey? OpenRun(StartupSource source, bool writable, bool create = false)
    {
        var hive = source == StartupSource.RegistryUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        string path = source == StartupSource.RegistryMachine32 ? Run32Path : RunPath;
        return create ? baseKey.CreateSubKey(path, writable) : baseKey.OpenSubKey(path, writable);
    }

    private static (RegistryKey Root, string SubKey) ApprovedLocation(StartupSource source) => source switch
    {
        StartupSource.RegistryUser => (Registry.CurrentUser, ApprovedPath + @"\Run"),
        StartupSource.RegistryMachine => (Registry.LocalMachine, ApprovedPath + @"\Run"),
        StartupSource.RegistryMachine32 => (Registry.LocalMachine, ApprovedPath + @"\Run32"),
        StartupSource.FolderUser => (Registry.CurrentUser, ApprovedPath + @"\StartupFolder"),
        _ => (Registry.LocalMachine, ApprovedPath + @"\StartupFolder"),
    };

    private static string? ReadApproved(StartupSource source, string name)
    {
        var (root, sub) = ApprovedLocation(source);
        using var key = root.OpenSubKey(sub);
        return key?.GetValue(name) is byte[] b ? Convert.ToBase64String(b) : null;
    }

    private static void DeleteApproved(StartupSource source, string name)
    {
        var (root, sub) = ApprovedLocation(source);
        using var key = root.OpenSubKey(sub, writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    private static void WriteApproved(StartupSource source, string name, string? base64)
    {
        if (base64 is null) return;
        var (root, sub) = ApprovedLocation(source);
        using var key = root.CreateSubKey(sub, writable: true);
        key.SetValue(name, Convert.FromBase64String(base64), RegistryValueKind.Binary);
    }
}
