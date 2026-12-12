namespace PcWorkbench.Core.Games;

/// <summary>The window in front: its process, program path, and whether it covers the whole screen.</summary>
public sealed record ForegroundApp(int Pid, string Path, bool FullScreen);

/// <summary>A game to start recording.</summary>
public sealed record GameStart(int Pid, string Path, bool Auto);

/// <summary>
/// Decides when a game has started, from what's in front every couple of seconds: a known game right away; any other
/// full-screen program once it has kept the graphics card busy for <see cref="AutoAfter"/> (loading screens may dip).
/// </summary>
public sealed class GameDetector
{
    public static readonly TimeSpan AutoAfter = TimeSpan.FromMinutes(2);
    public const float BusyGpuLoad = 50;

    private string? _candidate;
    private int _candidatePid;
    private TimeSpan _busy;
    private DateTime _last;

    public GameStart? Observe(DateTime now, ForegroundApp? front, Func<string, GameCatalog.Verdict> decide, float? gpuLoad)
    {
        var elapsed = _last == default ? TimeSpan.Zero : now - _last;
        _last = now;
        if (front is null) return Reset();

        switch (decide(front.Path))
        {
            case GameCatalog.Verdict.Game:
                Reset();
                return new GameStart(front.Pid, front.Path, Auto: false);
            case GameCatalog.Verdict.MaybeIfBusy when front.FullScreen:
                if (_candidate != front.Path || _candidatePid != front.Pid)
                {
                    _candidate = front.Path;
                    _candidatePid = front.Pid;
                    _busy = TimeSpan.Zero;
                    return null;
                }
                if (gpuLoad >= BusyGpuLoad) _busy += elapsed > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : elapsed;
                if (_busy < AutoAfter) return null;
                Reset();
                return new GameStart(front.Pid, front.Path, Auto: true);
            default:
                return Reset();
        }
    }

    /// <summary>True while a full-screen program is being watched (sensors are needed for its graphics load).</summary>
    public bool Watching => _candidate is not null;

    private GameStart? Reset()
    {
        _candidate = null;
        _candidatePid = 0;
        _busy = TimeSpan.Zero;
        return null;
    }
}
