using System.IO;
using PcWorkbench.Core.Bloatware;

namespace PcWorkbench.App.Services;

/// <summary>Once a day, checks whether Windows put back an app the user removed, and says so once per app. Never removes anything itself.</summary>
public sealed class BloatwareWatcher(BloatwareService service, TrayService tray) : IDisposable
{
    private Timer? _timer;
    private int _checking;

    public event EventHandler? ShowRequested;

    public void Start() => _timer = new Timer(_ => _ = CheckAsync(), null, TimeSpan.FromMinutes(6), TimeSpan.FromHours(24));

    private async Task CheckAsync()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            if (!service.HasHistory) return;
            var back = await service.NewlyReturnedAsync();
            if (back.Count == 0) return;
            tray.Notify(back.Count == 1 ? $"{back[0]} is back" : $"{back.Count} removed apps are back",
                (back.Count == 1 ? "You removed it earlier, and it's installed again." : string.Join(", ", back) + ".") + " Click to remove or keep.",
                warning: false, () => ShowRequested?.Invoke(this, EventArgs.Empty));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    public void Dispose() => _timer?.Dispose();
}
