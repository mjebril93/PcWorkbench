using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Remote;
using PcWorkbench.Core.Settings;
using PcWorkbench.Core.SystemInfo;
using QRCoder;

namespace PcWorkbench.App.ViewModels;

public sealed record DeviceRow(string Id, string Name, string Detail);

public sealed record ActivityRow2(string When, string Text);

/// <summary>Phone remote: turn it on, pair a phone with a QR code, see and remove paired phones, see what they did.</summary>
public partial class RemoteViewModel : ObservableObject
{
    private readonly RemoteServer _server;
    private readonly ISettingsStore _settings;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string? _qrFor;
    private bool _loading;

    public RemoteViewModel(RemoteServer server, ISettingsStore settings)
    {
        _server = server;
        _settings = settings;
        _timer.Tick += (_, _) => UpdateCode();
        _server.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        _server.Devices.Changed += (_, _) => Application.Current?.Dispatcher.BeginInvoke(Refresh);
    }

    public ObservableCollection<DeviceRow> Devices { get; } = [];
    public ObservableCollection<ActivityRow2> Activity { get; } = [];
    public bool IsElevated { get; } = Elevation.IsElevated || Environment.GetEnvironmentVariable("PCWORKBENCH_REMOTE_LOCALHOST") == "1";

    [ObservableProperty] private bool _isOn;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _warning;
    [ObservableProperty] private ImageSource? _qr;
    [ObservableProperty] private string _address = "";
    [ObservableProperty] private string _shortCode = "";
    [ObservableProperty] private string _codeText = "";
    [ObservableProperty] private bool _hasCode;
    [ObservableProperty] private bool _hasDevices;
    [ObservableProperty] private bool _hasActivity;

    partial void OnIsOnChanged(bool value)
    {
        if (_loading) return;
        if (value)
        {
            bool ok = _server.Start();
            _settings.Update(s => s.RemoteEnabled = ok);
            if (!ok)
            {
                _loading = true;
                IsOn = false;
                _loading = false;
            }
        }
        else
        {
            _server.Stop();
            _settings.Update(s => s.RemoteEnabled = false);
        }
        Refresh();
    }

    public void Activate()
    {
        Refresh();
        _timer.Start();
    }

    public void Deactivate() => _timer.Stop();

    private void Refresh()
    {
        _loading = true;
        IsOn = _server.IsRunning;
        _loading = false;
        Error = _server.Error ?? (IsElevated ? null : "Needs administrator: restart PcWorkbench as administrator to use the phone remote.");

        var address = Environment.GetEnvironmentVariable("PCWORKBENCH_REMOTE_LOCALHOST") == "1" ? System.Net.IPAddress.Loopback : RemoteNetwork.HomeAddress();
        Warning = !IsOn ? null
            : address is null ? "This PC doesn't seem to be on a home network (no Wi-Fi or Ethernet connection with a router)."
            : RemoteNetwork.OnPublicNetwork() ? "Windows treats this network as public, so phones can't reach the PC. In Windows Settings → Network → your connection, set the network profile to Private."
            : null;
        Address = address is null ? "" : RemoteNetwork.Url(address, _server.Port);

        Devices.Clear();
        foreach (var d in _server.Devices.All.OrderByDescending(d => d.LastSeen ?? d.Paired))
            Devices.Add(new DeviceRow(d.Id, d.Name, $"Paired {d.Paired:d MMM yyyy}" + (d.LastSeen is { } seen ? $" · last used {When(seen)}" : "")));
        HasDevices = Devices.Count > 0;

        Activity.Clear();
        foreach (var a in _server.Activity.Take(15)) Activity.Add(new ActivityRow2(When(a.Time), $"{a.Device}: {a.What}"));
        HasActivity = Activity.Count > 0;

        Summary = !IsOn ? "Off. Turn it on to control this PC from your phone's browser, on your home network."
            : $"On · {Devices.Count} phone{(Devices.Count == 1 ? "" : "s")} paired · only devices on your home network can connect";
        UpdateCode();
    }

    private void UpdateCode()
    {
        var code = _server.Code;
        var now = DateTime.Now;
        HasCode = IsOn && code is not null && code.IsValid(now) && Address.Length > 0;
        if (!HasCode)
        {
            Qr = null;
            _qrFor = null;
            CodeText = IsOn ? (code is { Used: true } ? "Phone paired. Make a new code to pair another one." : "The pairing code has expired.") : "";
            return;
        }
        string url = Address + "pair?code=" + code!.Long;
        if (_qrFor != url)
        {
            Qr = MakeQr(url);
            _qrFor = url;
        }
        ShortCode = code.Short[..3] + " " + code.Short[3..];
        var left = code.Expires - now;
        CodeText = $"Code works once, for {(int)left.TotalMinutes}:{left.Seconds:00} more";
    }

    private static ImageSource MakeQr(string text)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        byte[] png = new PngByteQRCode(data).GetGraphic(8);
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = new MemoryStream(png);
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static string When(DateTime t) =>
        t.Date == DateTime.Today ? t.ToString("HH:mm") : t.Date == DateTime.Today.AddDays(-1) ? "yesterday " + t.ToString("HH:mm") : t.ToString("d MMM HH:mm");

    [RelayCommand]
    private void NewCode()
    {
        if (!IsOn) return;
        _server.NewCode();
        Refresh();
    }

    [RelayCommand]
    private async Task RemoveAsync(DeviceRow device)
    {
        var confirm = new Wpf.Ui.Controls.MessageBox
        {
            Title = $"Remove {device.Name}?",
            Content = "It won't be able to control this PC any more. You can pair it again later with a new code.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
        };
        if (await confirm.ShowDialogAsync() != Wpf.Ui.Controls.MessageBoxResult.Primary) return;
        _server.Devices.Remove(device.Id);
        Refresh();
    }
}
