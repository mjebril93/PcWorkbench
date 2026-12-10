using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace PcWorkbench.App.CommandBar;

public partial class CommandBarWindow : Window
{
    private readonly CommandBarViewModel _vm;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    // Automated checks open the bar without taking focus from whatever the user is doing.
    private static readonly bool Background_ = Environment.GetEnvironmentVariable("PCWORKBENCH_NO_ACTIVATE") == "1";

    public CommandBarWindow(CommandBarViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
        ShowActivated = !Background_;
        vm.CloseRequested += (_, _) => HideBar();
        _tick.Tick += (_, _) => _vm.Tick();
        PreviewKeyDown += OnPreviewKeyDown;
        Deactivated += (_, _) => { if (!Background_ && IsVisible && !_vm.IsWorking) HideBar(); };
    }

    public void Toggle()
    {
        if (IsVisible) HideBar();
        else ShowBar(null);
    }

    public void ShowBar(string? query)
    {
        PlaceOnCurrentScreen();
        if (Background_)
        {
            // Automated check: render off-screen and not on top, so nothing appears over the user's work.
            Topmost = false;
            Left = -20000;
        }
        if (!IsVisible)
        {
            _vm.Opened();
            _tick.Start();
            Show();
        }
        if (query is not null)
        {
            _vm.Query = query;
            Input.CaretIndex = query.Length;
        }
        if (!Background_)
        {
            Activate();
            SetForegroundWindow(new WindowInteropHelper(this).Handle);
            Input.Focus();
            Keyboard.Focus(Input);
            Input.SelectAll();
        }
    }

    public void HideBar()
    {
        if (!IsVisible) return;
        _tick.Stop();
        Hide();
        _vm.Closed();
    }

    /// <summary>Centred horizontally, a fifth of the way down, on the screen the mouse is on.</summary>
    private void PlaceOnCurrentScreen()
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var source = PresentationSource.FromVisual(this);
        double scale = source?.CompositionTarget?.TransformToDevice.M11
                       ?? VisualTreeHelperDpi();
        Left = (area.Left + (area.Width - Width * scale) / 2) / scale;
        Top = (area.Top + area.Height * 0.2) / scale;
    }

    private static double VisualTreeHelperDpi()
    {
        using var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero);
        return g.DpiX / 96.0;
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                e.Handled = true;
                if (_vm.Selected?.Armed == true) { _vm.Selected.Armed = false; _vm.Status = null; }
                else HideBar();
                break;
            case Key.Down:
                e.Handled = true;
                _vm.Move(1);
                List.ScrollIntoView(_vm.Selected);
                break;
            case Key.Up:
                e.Handled = true;
                _vm.Move(-1);
                List.ScrollIntoView(_vm.Selected);
                break;
            case Key.Enter:
                e.Handled = true;
                await _vm.RunSelectedAsync();
                break;
        }
    }

    private async void OnItemDoubleClick(object sender, MouseButtonEventArgs e) => await _vm.RunSelectedAsync();

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
}
