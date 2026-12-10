using System.Diagnostics;
using Microsoft.Win32;
using Microsoft.Win32.TaskScheduler;

namespace PcWorkbench.Core.Startup;

public interface IStartupManager
{
    /// <summary>Reads every startup entry. Slow-ish (task scheduler): call off the UI thread.</summary>
    IReadOnlyList<StartupEntry> GetEntries();

    /// <summary>Enables/disables the entry the same way Task Manager does. Throws on failure (e.g. access denied).</summary>
    void SetEnabled(StartupEntry entry, bool enabled);
}

public sealed class StartupManager : IStartupManager
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Path = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    private readonly Func<DateTime> _utcNow;

    public StartupManager(Func<DateTime>? utcNow = null) => _utcNow = utcNow ?? (() => DateTime.UtcNow);

    public IReadOnlyList<StartupEntry> GetEntries()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, Registry.CurrentUser, RunPath, StartupSource.RegistryUser);
        ReadRun(list, Registry.LocalMachine, RunPath, StartupSource.RegistryMachine);
        ReadRun(list, Registry.LocalMachine, Run32Path, StartupSource.RegistryMachine32);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.FolderUser);
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.FolderCommon);
        ReadTasks(list);
        return list;
    }

    public void SetEnabled(StartupEntry entry, bool enabled)
    {
        // Tell Sentinel this switch was flipped by you, through PcWorkbench.
        Sentinel.OwnChanges.Record(Sentinel.WatchKind.Startup, Sentinel.SentinelSources.StartupKey(entry));
        if (entry.Source == StartupSource.ScheduledTask)
        {
            Sentinel.OwnChanges.Record(Sentinel.WatchKind.Task, entry.Key);
            using var task = TaskService.Instance.GetTask(entry.Key)
                ?? throw new InvalidOperationException($"Task '{entry.Key}' no longer exists.");
            task.Enabled = enabled;
            return;
        }

        var (root, subKey) = ApprovedLocation(entry.Source);
        using var key = root.CreateSubKey(subKey, writable: true)
            ?? throw new UnauthorizedAccessException($"Can't open {subKey}.");
        key.SetValue(entry.Key, StartupApprovedValue.Create(enabled, _utcNow()), RegistryValueKind.Binary);
    }

    private static (RegistryKey Root, string SubKey) ApprovedLocation(StartupSource source) => source switch
    {
        StartupSource.RegistryUser => (Registry.CurrentUser, ApprovedPath + @"\Run"),
        StartupSource.RegistryMachine => (Registry.LocalMachine, ApprovedPath + @"\Run"),
        StartupSource.RegistryMachine32 => (Registry.LocalMachine, ApprovedPath + @"\Run32"),
        StartupSource.FolderUser => (Registry.CurrentUser, ApprovedPath + @"\StartupFolder"),
        StartupSource.FolderCommon => (Registry.LocalMachine, ApprovedPath + @"\StartupFolder"),
        _ => throw new ArgumentOutOfRangeException(nameof(source)),
    };

    private static bool IsApproved(StartupSource source, string name)
    {
        var (root, subKey) = ApprovedLocation(source);
        using var key = root.OpenSubKey(subKey);
        return StartupApprovedValue.IsEnabled(key?.GetValue(name) as byte[]);
    }

    private static void ReadRun(List<StartupEntry> list, RegistryKey root, string path, StartupSource source)
    {
        // Open the 64-bit view explicitly so WOW6432Node is read as written, regardless of process bitness.
        using var baseKey = RegistryKey.OpenBaseKey(root == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
            RegistryView.Registry64);
        using var key = baseKey.OpenSubKey(path);
        if (key is null) return;
        foreach (string name in key.GetValueNames())
        {
            if (string.IsNullOrEmpty(name)) continue; // the (Default) value
            string command = key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
            string? exe = CommandLine.ExtractExecutable(command);
            list.Add(new StartupEntry(name, name, source, command, exe, Publisher(exe), IsApproved(source, name)));
        }
    }

    private static void ReadFolder(List<StartupEntry> list, string folder, StartupSource source)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string file in Directory.EnumerateFiles(folder))
        {
            string fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

            string? target = file;
            string command = file;
            if (Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                && Shortcut.TryResolve(file) is { } link)
            {
                target = link.Target;
                command = string.IsNullOrEmpty(link.Arguments) ? $"\"{link.Target}\"" : $"\"{link.Target}\" {link.Arguments}";
            }
            string? exe = target is not null && File.Exists(target) ? target : null;
            list.Add(new StartupEntry(Path.GetFileNameWithoutExtension(file), fileName, source, command, exe,
                Publisher(exe), IsApproved(source, fileName)));
        }
    }

    private static void ReadTasks(List<StartupEntry> list)
    {
        try
        {
            foreach (var task in TaskService.Instance.AllTasks)
            {
                using (task)
                {
                    // Microsoft's own tasks are part of Windows; Task Manager doesn't list them either.
                    if (task.Path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!task.Definition.Triggers.Any(t => t.TriggerType is TaskTriggerType.Logon)) continue;
                    var exec = task.Definition.Actions.OfType<ExecAction>().FirstOrDefault();
                    if (exec is null) continue;

                    string command = string.IsNullOrEmpty(exec.Arguments) ? $"\"{exec.Path}\"" : $"\"{exec.Path}\" {exec.Arguments}";
                    string? exe = CommandLine.ExtractExecutable(exec.Path);
                    list.Add(new StartupEntry(task.Name, task.Path, StartupSource.ScheduledTask, command, exe,
                        Publisher(exe), task.Enabled));
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // Task Scheduler unavailable: show registry and folder entries only.
        }
    }

    private static string? Publisher(string? exe)
    {
        if (exe is null) return null;
        try
        {
            string? company = FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim();
            return string.IsNullOrEmpty(company) ? null : company;
        }
        catch (Exception) { return null; }
    }
}
