using System.Diagnostics;
using System.ComponentModel;
using System.Security.Principal;

namespace PcWorkbench.Core.SystemInfo;

public static class Elevation
{
    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Starts this executable again with the UAC "runas" verb. Returns false if the user declined the prompt.</summary>
    public static bool TryRestartElevated(string arguments = "")
    {
        string? exe = Environment.ProcessPath;
        if (exe is null) return false;
        try
        {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception)
        {
            return false; // user clicked "No" on the UAC prompt
        }
    }
}
