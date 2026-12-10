using System.ComponentModel;
using System.Runtime.CompilerServices;
using PcWorkbench.Mouse.Devices;

namespace PcWorkbench.App.Mouse;

/// <summary>Backs the Devices tab: a read-only HID device list, scanned only when asked.</summary>
public sealed class DevicesViewModel : INotifyPropertyChanged
{
    private readonly IHidEnumerator _enumerator;
    private string _report = "Press Scan to list connected HID devices.";
    private string _status = "";

    public DevicesViewModel(IHidEnumerator enumerator)
    {
        _enumerator = enumerator;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Report { get => _report; private set => Set(ref _report, value); }
    public string Status { get => _status; set => Set(ref _status, value); }

    public void Scan()
    {
        var devices = _enumerator.Enumerate();
        Report = DeviceReport.Format(devices);
        Status = $"Scanned at {DateTime.Now:T}. Nothing was sent to any device.";
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
