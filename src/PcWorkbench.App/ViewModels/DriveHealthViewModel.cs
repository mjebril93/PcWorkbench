using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PcWorkbench.Core.Common;
using PcWorkbench.Core.Drives;
using PcWorkbench.Core.SystemInfo;

namespace PcWorkbench.App.ViewModels;

public sealed record Stat(string Label, string Value);

public sealed class DriveCard
{
    public DriveCard(DriveHealth d, bool elevated)
    {
        Model = d.Model;
        Subtitle = string.Join(" · ", new[] { d.MediaType, d.BusType, ByteSize.Format(d.SizeBytes), d.Firmware is null ? null : "Firmware " + d.Firmware }
            .Where(s => !string.IsNullOrEmpty(s)));
        (HealthText, HealthBrush) = d.Health switch
        {
            DriveHealthState.Healthy => ("Healthy", Brush("SystemFillColorSuccessBrush")),
            DriveHealthState.Warning => ("Warning", Brush("SystemFillColorCautionBrush")),
            DriveHealthState.Unhealthy => ("Unhealthy: back up now", Brush("SystemFillColorCriticalBrush")),
            _ => ("Unknown", Brush("TextFillColorSecondaryBrush")),
        };
        Status = d.OperationalStatus is { } s && s != "OK" ? $"Windows reports: {s}" : null;

        var stats = new List<Stat>();
        if (d.TemperatureC is int t) stats.Add(new("Temperature", $"{t} °C" + (d.TemperatureMaxC is int m ? $" (max {m} °C)" : "")));
        if (d.LifeRemainingPercent is int life) stats.Add(new("Life remaining", $"{life}%"));
        if (d.PowerOnHours is long h) stats.Add(new("Powered on", FormatHours(h)));
        if (d.StartStopCycles is long c && c > 0) stats.Add(new("Power cycles", $"{c:N0}"));
        if (d.ReadErrors is long re || d.WriteErrors is long) stats.Add(new("Read / write errors", $"{d.ReadErrors ?? 0:N0} / {d.WriteErrors ?? 0:N0}"));
        Stats = stats;

        Note = d.HasReliabilityData ? null
            : elevated ? "This drive doesn't report temperature, wear or power-on hours to Windows."
            : "Restart as administrator to see temperature, wear and power-on hours.";
    }

    public string Model { get; }
    public string Subtitle { get; }
    public string HealthText { get; }
    public Brush? HealthBrush { get; }
    public string? Status { get; }
    public IReadOnlyList<Stat> Stats { get; }
    public string? Note { get; }

    private static string FormatHours(long h) =>
        h < 48 ? $"{h:N0} h" : h < 24 * 365 ? $"{h / 24.0:N0} days ({h:N0} h)" : $"{h / (24 * 365.0):0.0} years ({h:N0} h)";

    private static Brush? Brush(string key) => Application.Current?.TryFindResource(key) as Brush;
}

public partial class DriveHealthViewModel(IDriveHealthService service) : ObservableObject
{
    private bool _loaded;

    public ObservableCollection<DriveCard> Drives { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    private bool _isLoading;

    [ObservableProperty] private string _summary = "";

    public async Task ActivateAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    private bool CanRefresh() => !IsLoading;

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsLoading = true;
        try
        {
            var drives = await Task.Run(service.GetDrives);
            bool elevated = Elevation.IsElevated;
            Drives.Clear();
            foreach (var d in drives) Drives.Add(new DriveCard(d, elevated));
            int bad = drives.Count(d => d.Health is DriveHealthState.Warning or DriveHealthState.Unhealthy);
            Summary = drives.Count == 0 ? "No physical drives reported." :
                bad == 0 ? $"{drives.Count} {(drives.Count == 1 ? "drive" : "drives")} · all report healthy."
                         : $"{bad} of {drives.Count} drives report a problem. Back up important files.";
        }
        finally
        {
            IsLoading = false;
        }
    }
}
