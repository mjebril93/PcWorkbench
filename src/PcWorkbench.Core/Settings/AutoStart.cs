using Microsoft.Win32.TaskScheduler;

namespace PcWorkbench.Core.Settings;

public interface IAutoStart
{
    bool IsEnabled { get; }
    /// <summary>Path of the program the existing task starts, if any.</summary>
    string? RegisteredPath { get; }
    void Enable(string exePath);
    void Disable();
}

/// <summary>
/// "Start at sign-in" through a Task Scheduler task with highest privileges. A plain Run key can't be used:
/// Windows silently skips Run entries for programs that require administrator rights. Creating it needs admin.
/// </summary>
public sealed class AutoStart(string taskName = "PcWorkbench") : IAutoStart
{
    public bool IsEnabled => Find() is { } t && Dispose(t, t.Enabled);

    public string? RegisteredPath
    {
        get
        {
            using var t = Find();
            return t?.Definition.Actions.OfType<ExecAction>().FirstOrDefault()?.Path;
        }
    }

    public void Enable(string exePath)
    {
        var ts = TaskService.Instance;
        using var td = ts.NewTask();
        td.RegistrationInfo.Description = "Starts PcWorkbench in the system tray when you sign in, for temperature alerts.";
        string user = Environment.UserDomainName + "\\" + Environment.UserName;
        td.Triggers.Add(new LogonTrigger { UserId = user, Delay = TimeSpan.FromSeconds(15) });
        td.Actions.Add(new ExecAction(exePath, "--tray", Path.GetDirectoryName(exePath)));
        td.Principal.UserId = user;
        td.Principal.LogonType = TaskLogonType.InteractiveToken;
        td.Principal.RunLevel = TaskRunLevel.Highest;
        td.Settings.DisallowStartIfOnBatteries = false;
        td.Settings.StopIfGoingOnBatteries = false;
        td.Settings.ExecutionTimeLimit = TimeSpan.Zero;
        td.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
        ts.RootFolder.RegisterTaskDefinition(taskName, td, TaskCreation.CreateOrUpdate, user, null, TaskLogonType.InteractiveToken);
    }

    public void Disable()
    {
        if (Find() is { } t)
        {
            t.Dispose();
            TaskService.Instance.RootFolder.DeleteTask(taskName, exceptionOnNotExists: false);
        }
    }

    private Microsoft.Win32.TaskScheduler.Task? Find()
    {
        try { return TaskService.Instance.GetTask("\\" + taskName); }
        catch (Exception) { return null; }
    }

    private static bool Dispose(IDisposable d, bool result)
    {
        d.Dispose();
        return result;
    }
}
