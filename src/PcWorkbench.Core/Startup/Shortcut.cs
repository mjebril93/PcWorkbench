using System.Runtime.InteropServices;

namespace PcWorkbench.Core.Startup;

internal static class Shortcut
{
    public sealed record Link(string Target, string Arguments);

    /// <summary>Reads a .lnk file's target and arguments through the shell's WScript.Shell COM object.</summary>
    public static Link? TryResolve(string lnkPath)
    {
        object? shell = null, link = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type is null) return null;
            shell = Activator.CreateInstance(type);
            link = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, [lnkPath]);
            if (link is null) return null;
            var linkType = link.GetType();
            string target = linkType.InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, link, null) as string ?? "";
            string args = linkType.InvokeMember("Arguments", System.Reflection.BindingFlags.GetProperty, null, link, null) as string ?? "";
            return string.IsNullOrEmpty(target) ? null : new Link(target, args);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (link is not null && Marshal.IsComObject(link)) Marshal.ReleaseComObject(link);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.ReleaseComObject(shell);
        }
    }
}
