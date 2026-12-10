using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PcWorkbench.Core.Timeline;

namespace PcWorkbench.App.Controls;

/// <summary>
/// A whole day on one chart: CPU load, CPU temperature and GPU load (0–100, % or °C), busy moments shaded,
/// gaps (PC off or asleep) left empty. Click or drag to pick a minute.
/// </summary>
public sealed class TimelineChart : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(IReadOnlyList<TimelineSample>), typeof(TimelineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MomentsProperty = DependencyProperty.Register(
        nameof(Moments), typeof(IReadOnlyList<BusyMoment>), typeof(TimelineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty DayProperty = DependencyProperty.Register(
        nameof(Day), typeof(DateTime), typeof(TimelineChart),
        new FrameworkPropertyMetadata(DateTime.Today, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SelectedTimeProperty = DependencyProperty.Register(
        nameof(SelectedTime), typeof(DateTime?), typeof(TimelineChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty VersionProperty = DependencyProperty.Register(
        nameof(Version), typeof(int), typeof(TimelineChart),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<TimelineSample>? Samples { get => (IReadOnlyList<TimelineSample>?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    public IReadOnlyList<BusyMoment>? Moments { get => (IReadOnlyList<BusyMoment>?)GetValue(MomentsProperty); set => SetValue(MomentsProperty, value); }
    public DateTime Day { get => (DateTime)GetValue(DayProperty); set => SetValue(DayProperty, value); }
    public DateTime? SelectedTime { get => (DateTime?)GetValue(SelectedTimeProperty); set => SetValue(SelectedTimeProperty, value); }
    /// <summary>Bump to redraw after samples were appended to the same list.</summary>
    public int Version { get => (int)GetValue(VersionProperty); set => SetValue(VersionProperty, value); }

    public static readonly Color CpuColor = Color.FromRgb(0x4C, 0xC2, 0xFF);
    public static readonly Color TempColor = Color.FromRgb(0xF5, 0xA0, 0x4C);
    public static readonly Color GpuColor = Color.FromRgb(0x6C, 0xCB, 0x5F);

    private const double Left = 34, Right = 8, Top = 8, Bottom = 22;
    private double? _hoverX;

    private static readonly Pen Grid = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)), 1));
    private static readonly Brush Label = Frozen(new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush Shade = Frozen(new SolidColorBrush(Color.FromArgb(0x26, 0xF5, 0xA0, 0x4C)));
    private static readonly Pen Selected = Frozen(new Pen(new SolidColorBrush(Colors.White), 1.5));
    private static readonly Pen Hover = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF)), 1) { DashStyle = DashStyles.Dash });
    private static readonly Pen CpuPen = Frozen(new Pen(new SolidColorBrush(CpuColor), 1.4));
    private static readonly Pen TempPen = Frozen(new Pen(new SolidColorBrush(TempColor), 1.4));
    private static readonly Pen GpuPen = Frozen(new Pen(new SolidColorBrush(GpuColor), 1.2));

    private static T Frozen<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    public TimelineChart()
    {
        Cursor = Cursors.Cross;
        MinHeight = 160;
    }

    private Rect Plot => new(Left, Top, Math.Max(1, ActualWidth - Left - Right), Math.Max(1, ActualHeight - Top - Bottom));

    private double X(DateTime t) => Plot.Left + (t - Day.Date).TotalMinutes / 1440.0 * Plot.Width;
    private double Y(double v) => Plot.Bottom - Math.Clamp(v, 0, 100) / 100.0 * Plot.Height;

    private DateTime TimeAt(double x)
    {
        double minutes = Math.Clamp((x - Plot.Left) / Plot.Width, 0, 1) * 1440;
        return Day.Date.AddMinutes(Math.Min(1439, Math.Round(minutes)));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var plot = Plot;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // hit-testable everywhere
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Grid: 0/25/50/75/100 and every 3 hours.
        foreach (int v in new[] { 0, 25, 50, 75, 100 })
        {
            double y = Y(v);
            dc.DrawLine(Grid, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(dc, v.ToString(CultureInfo.InvariantCulture), new Point(plot.Left - 6, y), dpi, alignRight: true, center: true);
        }
        for (int h = 0; h <= 24; h += 3)
        {
            double x = plot.Left + h / 24.0 * plot.Width;
            dc.DrawLine(Grid, new Point(x, plot.Top), new Point(x, plot.Bottom));
            DrawText(dc, h == 24 ? "24:00" : $"{h:00}:00", new Point(x, plot.Bottom + 4), dpi, centerX: true);
        }

        foreach (var m in Moments ?? [])
            dc.DrawRectangle(Shade, null, new Rect(new Point(X(m.Start), plot.Top), new Point(Math.Max(X(m.End), X(m.Start) + 2), plot.Bottom)));

        var samples = Samples;
        if (samples is { Count: > 0 })
        {
            DrawSeries(dc, samples, s => s.GpuLoad, GpuPen);
            DrawSeries(dc, samples, s => s.CpuTemp, TempPen);
            DrawSeries(dc, samples, s => s.CpuLoad, CpuPen);
        }

        if (_hoverX is { } hx && hx >= plot.Left && hx <= plot.Right)
        {
            dc.DrawLine(Hover, new Point(hx, plot.Top), new Point(hx, plot.Bottom));
            DrawText(dc, TimeAt(hx).ToString("HH:mm"), new Point(hx + 4, plot.Top), dpi);
        }
        if (SelectedTime is { } sel && sel.Date == Day.Date)
        {
            double x = X(sel);
            dc.DrawLine(Selected, new Point(x, plot.Top), new Point(x, plot.Bottom));
        }
    }

    private void DrawSeries(DrawingContext dc, IReadOnlyList<TimelineSample> samples, Func<TimelineSample, float?> value, Pen pen)
    {
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            bool open = false;
            DateTime last = DateTime.MinValue;
            foreach (var s in samples)
            {
                if (value(s) is not { } v)
                {
                    open = false;
                    continue;
                }
                var p = new Point(X(s.Time), Y(v));
                if (!open || s.Time - last > TimeSpan.FromMinutes(3)) // PC was off or asleep: leave a gap
                    ctx.BeginFigure(p, false, false);
                else
                    ctx.LineTo(p, true, false);
                open = true;
                last = s.Time;
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, pen, geo);
    }

    private static void DrawText(DrawingContext dc, string text, Point at, double dpi, bool alignRight = false, bool center = false, bool centerX = false)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10.5, Label, dpi);
        double x = alignRight ? at.X - ft.Width : centerX ? at.X - ft.Width / 2 : at.X;
        double y = center ? at.Y - ft.Height / 2 : at.Y;
        dc.DrawText(ft, new Point(x, y));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        _hoverX = e.GetPosition(this).X;
        if (e.LeftButton == MouseButtonState.Pressed) SelectedTime = TimeAt(_hoverX.Value);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _hoverX = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        SelectedTime = TimeAt(e.GetPosition(this).X);
        CaptureMouse();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
}
