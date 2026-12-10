using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace PcWorkbench.App.Controls;

/// <summary>A fixed-capacity rolling series. Null values leave a gap.</summary>
public sealed class ChartSeries(string name, Color color, int capacity)
{
    private readonly Queue<double?> _values = new();

    public string Name { get; } = name;
    public Brush Brush { get; } = Freeze(new SolidColorBrush(color));
    public int Capacity { get; } = capacity;
    public IReadOnlyCollection<double?> Values => _values;

    public void Push(double? value)
    {
        _values.Enqueue(value);
        while (_values.Count > Capacity) _values.Dequeue();
    }

    private static T Freeze<T>(T f) where T : Freezable { f.Freeze(); return f; }
}

/// <summary>
/// Minimal live line chart (no external charting dependency): gridlines at 25% steps, one polyline per series,
/// newest sample at the right edge. Bump <see cref="Version"/> to redraw.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty SeriesProperty = DependencyProperty.Register(
        nameof(Series), typeof(IReadOnlyList<ChartSeries>), typeof(LineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(LineChart),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VersionProperty = DependencyProperty.Register(
        nameof(Version), typeof(int), typeof(LineChart),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(LineChart),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<ChartSeries>? Series { get => (IReadOnlyList<ChartSeries>?)GetValue(SeriesProperty); set => SetValue(SeriesProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public int Version { get => (int)GetValue(VersionProperty); set => SetValue(VersionProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }

    private const double LabelWidth = 40;

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth - LabelWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        var gridBrush = (TryFindResource("ControlStrokeColorDefaultBrush") as Brush) ?? Brushes.Gray;
        var labelBrush = (TryFindResource("TextFillColorTertiaryBrush") as Brush) ?? Brushes.Gray;
        var gridPen = new Pen(gridBrush, 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Transparent background so the whole area is hit-testable and has a consistent bounds.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, h));

        for (int i = 0; i <= 4; i++)
        {
            double y = Math.Round(h * i / 4) + 0.5;
            dc.DrawLine(gridPen, new Point(LabelWidth, y), new Point(ActualWidth, y));
            var label = new FormattedText($"{FormatTick(Maximum * (4 - i) / 4)}{Unit}", CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, labelBrush, dpi);
            double ly = Math.Clamp(y - label.Height / 2, 0, h - label.Height);
            dc.DrawText(label, new Point(0, ly));
        }

        if (Series is null) return;
        foreach (var series in Series)
        {
            var pen = new Pen(series.Brush, 2) { LineJoin = PenLineJoin.Round };
            var values = series.Values.ToArray();
            double step = w / Math.Max(1, series.Capacity - 1);
            double x0 = ActualWidth - (values.Length - 1) * step; // newest sample at the right edge

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                bool drawing = false;
                for (int i = 0; i < values.Length; i++)
                {
                    if (values[i] is not double v) { drawing = false; continue; }
                    var p = new Point(x0 + i * step, h - Math.Clamp(v / Maximum, 0, 1) * h);
                    if (!drawing) { ctx.BeginFigure(p, false, false); drawing = true; }
                    else ctx.LineTo(p, true, false);
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }
    }

    /// <summary>Whole numbers for big scales, one or two decimals for small ones (e.g. a 1 Mb/s traffic scale).</summary>
    private static string FormatTick(double v) => v == 0 || Math.Abs(v) >= 10 ? $"{v:0}" : Math.Abs(v) >= 1 ? $"{v:0.#}" : $"{v:0.##}";
}
