using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;
using Lhm = LibreHardwareMonitor.Hardware;

namespace PcWorkbench.Core.Hardware;

/// <summary>
/// Wraps LibreHardwareMonitor's <see cref="Computer"/>. All calls into the library happen on one dedicated
/// polling thread, because the library is not thread-safe. Polling only runs while at least one page needs it.
/// </summary>
public sealed class HardwareMonitorService : IHardwareMonitorService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    /// <summary>When only background jobs need sensors: a temperature every few seconds is plenty.</summary>
    public static readonly TimeSpan BackgroundInterval = TimeSpan.FromSeconds(5);
    /// <summary>Drives are the slowest to read (SMART); in the background their temperature is refreshed less often.</summary>
    private static readonly TimeSpan BackgroundStorageInterval = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _active = new(false);
    private readonly CancellationTokenSource _cts = new();
    private Computer? _computer;
    private Thread? _thread;
    private int _users;
    private int _backgroundUsers;
    private DateTime _storageRead;
    private volatile bool _resetRequested;

    public event EventHandler<HardwareSnapshot>? Updated;

    public HardwareSnapshot Latest { get; private set; } = HardwareSnapshot.Empty;

    public bool IsReady { get; private set; }

    public bool IsLowLevelDriverInstalled { get; } = DetectPawnIo();

    // Opening the driver needs admin rights, so both are required for real CPU/board readings.
    private readonly bool _lowLevelAccess = DetectPawnIo() && SystemInfo.Elevation.IsElevated;

    public void Acquire()
    {
        lock (_gate)
        {
            _users++;
            Wake();
        }
        _speedUp.Set();   // a page just opened: read now rather than at the end of a 5 s background wait
    }

    public void Release()
    {
        lock (_gate)
        {
            if (_users == 0) return;
            _users--;
            if (_users + _backgroundUsers == 0) _active.Reset();
        }
    }

    public void AcquireBackground()
    {
        lock (_gate)
        {
            _backgroundUsers++;
            Wake();
        }
    }

    public void ReleaseBackground()
    {
        lock (_gate)
        {
            if (_backgroundUsers == 0) return;
            _backgroundUsers--;
            if (_users + _backgroundUsers == 0) _active.Reset();
        }
    }

    private readonly AutoResetEvent _speedUp = new(false);

    private void Wake()
    {
        _active.Set();
        if (_thread is not null) return;
        _thread = new Thread(Run) { IsBackground = true, Name = "HardwareMonitor" };
        _thread.Start();
    }

    private bool OnlyBackground
    {
        get { lock (_gate) return _users == 0; }
    }

    public void ResetMinMax() => _resetRequested = true;

    // One thread for the app's lifetime: the library must only be touched from a single thread.
    private void Run()
    {
        var token = _cts.Token;
        try
        {
            _computer = OpenComputer();
            IsReady = true;
            while (!token.IsCancellationRequested)
            {
                _active.Wait(token); // paused while no page is showing sensors

                if (_resetRequested)
                {
                    _resetRequested = false;
                    foreach (var hw in _computer.Hardware) ResetRecursive(hw);
                }

                bool background = OnlyBackground;
                bool readStorage = !background || DateTime.UtcNow - _storageRead >= BackgroundStorageInterval;
                foreach (var hw in _computer.Hardware)
                {
                    if (hw.HardwareType == Lhm.HardwareType.Storage && !readStorage) continue;
                    hw.Accept(UpdateVisitor.Instance);
                }
                if (readStorage) _storageRead = DateTime.UtcNow;
                Latest = BuildSnapshot(_computer, _lowLevelAccess);
                Updated?.Invoke(this, Latest);
                WaitHandle.WaitAny([token.WaitHandle, _speedUp], background ? BackgroundInterval : Interval);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // A broken sensor driver must never take the app down; the page just stops updating.
        }
        finally
        {
            _computer?.Close();
        }
    }

    private static Computer OpenComputer()
    {
        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = true,
            IsControllerEnabled = true,
        };
        computer.Open();
        return computer;
    }

    private static HardwareSnapshot BuildSnapshot(Computer computer, bool lowLevelAccess)
    {
        var devices = new List<DeviceReading>();
        foreach (var hw in computer.Hardware)
        {
            var kind = MapDevice(hw.HardwareType);
            var sensors = new List<SensorReading>();
            Collect(hw, sensors);
            // Without the driver (or without admin rights to open it), CPU clocks/power/voltages are placeholders
            // (0 MHz, 0 W, fixed VID). Only load is real.
            if (kind == DeviceKind.Cpu && !lowLevelAccess)
                sensors.RemoveAll(x => x.Kind != SensorKind.Load && !(x.Kind == SensorKind.Temperature && x.Value is not null));
            // Motherboard sensors live on sub-hardware (the Super I/O chip); keep them under the board.
            if (sensors.Count > 0)
                devices.Add(new DeviceReading(hw.Identifier.ToString(), hw.Name, kind, sensors));
        }
        return new HardwareSnapshot(DateTime.Now, devices, HeadlinePicker.Pick(devices));
    }

    private static void Collect(IHardware hw, List<SensorReading> into)
    {
        foreach (var s in hw.Sensors)
        {
            var kind = MapSensor(s.SensorType);
            if (kind is null) continue;
            // Without the low-level driver the library reports CPU/board temps as exactly 0 °C. Treat that as "no reading".
            if (kind == SensorKind.Temperature)
                into.Add(new SensorReading(s.Identifier.ToString(), s.Name, kind.Value, Real(s.Value), Real(s.Min), Real(s.Max)));
            else
                into.Add(new SensorReading(s.Identifier.ToString(), s.Name, kind.Value, s.Value, s.Min, s.Max));
        }
        foreach (var sub in hw.SubHardware) Collect(sub, into);
    }

    private static float? Real(float? temp) => temp is > 0 ? temp : null;

    private static void ResetRecursive(IHardware hw)
    {
        foreach (var s in hw.Sensors)
        {
            s.ResetMin();
            s.ResetMax();
        }
        foreach (var sub in hw.SubHardware) ResetRecursive(sub);
    }

    private static DeviceKind MapDevice(HardwareType type) => type switch
    {
        HardwareType.Cpu => DeviceKind.Cpu,
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => DeviceKind.Gpu,
        HardwareType.Memory => DeviceKind.Memory,
        HardwareType.Storage => DeviceKind.Storage,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => DeviceKind.Motherboard,
        _ => DeviceKind.Other,
    };

    private static SensorKind? MapSensor(SensorType type) => type switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Power => SensorKind.Power,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Data => SensorKind.Data,
        _ => null, // skip throughput, timings, small data etc. to keep the page readable
    };

    private static bool DetectPawnIo()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
        return key is not null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(3));
    }

    private sealed class UpdateVisitor : IVisitor
    {
        public static readonly UpdateVisitor Instance = new();

        public void VisitComputer(Lhm.IComputer computer) => computer.Traverse(this);

        public void VisitHardware(IHardware hardware)
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware) sub.Accept(this);
        }

        public void VisitSensor(ISensor sensor) { }

        public void VisitParameter(IParameter parameter) { }
    }
}
