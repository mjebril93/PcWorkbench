namespace PcWorkbench.Core.Hardware;

public interface IHardwareMonitorService : IDisposable
{
    /// <summary>Raised on a background thread after each poll.</summary>
    event EventHandler<HardwareSnapshot>? Updated;

    HardwareSnapshot Latest { get; }

    /// <summary>True once the sensor library has finished its (slow) first scan of the hardware.</summary>
    bool IsReady { get; }

    /// <summary>
    /// Whether the PawnIO kernel driver is installed. Without it the library can't read CPU and
    /// motherboard (Super I/O) temperatures, fans and voltages; GPU and drive sensors still work.
    /// </summary>
    bool IsLowLevelDriverInstalled { get; }

    /// <summary>Starts polling (idempotent). Several pages can call this; each must call <see cref="Release"/>.</summary>
    void Acquire();

    void Release();

    /// <summary>
    /// Like <see cref="Acquire"/> for background jobs (tray temperature, alerts, game detection): while only these
    /// are running, sensors are read every few seconds instead of every second. Each must call <see cref="ReleaseBackground"/>.
    /// </summary>
    void AcquireBackground();

    void ReleaseBackground();

    void ResetMinMax();
}
