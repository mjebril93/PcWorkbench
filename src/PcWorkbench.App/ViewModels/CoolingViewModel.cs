using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PcWorkbench.App.Services;
using PcWorkbench.Core.Timeline;
using Wpf.Ui.Controls;

namespace PcWorkbench.App.ViewModels;

public sealed record CoolingCard(string Device, string Title, string Text, SymbolRegular Icon, Brush Accent);

public sealed record MonthRow(string Month, string Cpu, string Gpu);

/// <summary>The Hardware monitor's "Cooling health" section (dust and thermal-paste detector).</summary>
public partial class CoolingViewModel(CoolingWatcher watcher) : ObservableObject
{
    private static readonly Brush Green = Freeze(0x3F, 0xB9, 0x50);
    private static readonly Brush Orange = Freeze(0xF5, 0x9E, 0x0B);
    private static readonly Brush Red = Freeze(0xE5, 0x48, 0x4D);
    private static readonly Brush Grey = Freeze(0x9A, 0x9A, 0x9A);

    public ObservableCollection<CoolingCard> Cards { get; } = [];
    public ObservableCollection<MonthRow> Months { get; } = [];
    [ObservableProperty] private bool _hasMonths;

    public async Task RefreshAsync()
    {
        await watcher.RefreshAsync();
        Cards.Clear();
        foreach (var v in watcher.Verdicts)
        {
            var (icon, brush) = v.Status switch
            {
                CoolingStatus.Normal => (SymbolRegular.CheckmarkCircle24, Green),
                CoolingStatus.Watch => (SymbolRegular.Warning24, Orange),
                CoolingStatus.CheckCooling => (SymbolRegular.ErrorCircle24, Red),
                _ => (SymbolRegular.HourglassHalf24, Grey),
            };
            string device = v.Device == "CPU" ? "Processor" : "Graphics card";
            Cards.Add(new CoolingCard(device, v.Title, v.Text, icon, brush));
        }
        Months.Clear();
        foreach (var m in watcher.Months.Take(12))
            Months.Add(new MonthRow(m.Month.ToString("MMMM yyyy", CultureInfo.CurrentCulture), Fmt(m.CpuRise), Fmt(m.GpuRise)));
        HasMonths = Months.Count > 0;
    }

    private static string Fmt(float? rise) => rise is { } r ? $"+{r:0} °C" : "–";

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
