using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PcWorkbench.Core.CommandBar;

/// <summary>An app from the Start menu's "All apps" list (desktop and Store apps alike).</summary>
public sealed record LaunchableApp(string Name, string ParsingPath);

public interface IAppIndex
{
    IReadOnlyList<LaunchableApp> Apps { get; }
    /// <summary>Rebuilds the list in the background (cheap to call often; at most once a minute).</summary>
    void RefreshInBackground();
    void Launch(LaunchableApp app);
}

/// <summary>
/// Reads shell:AppsFolder, the same list as Start's "All apps". Launching goes through Explorer, so apps start
/// as the normal user even though PcWorkbench itself runs as administrator.
/// </summary>
public sealed class AppIndex : IAppIndex
{
    private static readonly string[] Noise = ["uninstall", "readme", "release notes", "help", "documentation", "website", "manual", "license"];
    private volatile IReadOnlyList<LaunchableApp> _apps = [];
    private DateTime _lastRefresh = DateTime.MinValue;
    private int _refreshing;

    public IReadOnlyList<LaunchableApp> Apps => _apps;

    public void RefreshInBackground()
    {
        if (DateTime.UtcNow - _lastRefresh < TimeSpan.FromMinutes(1) || Interlocked.Exchange(ref _refreshing, 1) == 1) return;
        var thread = new Thread(() =>
        {
            try
            {
                _apps = Read();
                _lastRefresh = DateTime.UtcNow;
            }
            catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        }) { IsBackground = true, Name = "AppIndex" };
        thread.SetApartmentState(ApartmentState.STA); // Shell COM objects need STA
        thread.Start();
    }

    private static List<LaunchableApp> Read()
    {
        var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new COMException("No shell");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic folder = shell.NameSpace("shell:AppsFolder");
            var list = new List<LaunchableApp>();
            foreach (dynamic item in folder.Items())
            {
                string name = item.Name;
                string path = item.Path;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path)) continue;
                if (Noise.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;
                if (path.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new LaunchableApp(name, path));
            }
            return list.DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).OrderBy(a => a.Name).ToList();
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }
    }

    public void Launch(LaunchableApp app) =>
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"shell:AppsFolder\\{app.ParsingPath}\"") { UseShellExecute = false });
}
