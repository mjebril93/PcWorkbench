using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using static PcWorkbench.Mouse.Windows.NativeMethods;

namespace PcWorkbench.Mouse.Windows;

/// <summary>Reads and writes mouse settings through the Win32 SystemParametersInfo API.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsMouseSettingsProvider : IMouseSettingsProvider
{
    private const uint Persist = SPIF_UPDATEINIFILE | SPIF_SENDCHANGE;

    // Windows' own values for "Enhance pointer precision" on/off: {threshold1, threshold2, acceleration}.
    private static readonly int[] PrecisionOn = [6, 10, 1];
    private static readonly int[] PrecisionOff = [0, 0, 0];

    public MouseSettings Read()
    {
        uint speed = 0;
        Check(SystemParametersInfo(SPI_GETMOUSESPEED, 0, ref speed, 0), "read pointer speed");

        var accel = new int[3];
        Check(SystemParametersInfo(SPI_GETMOUSE, 0, accel, 0), "read pointer precision");

        uint lines = 0;
        Check(SystemParametersInfo(SPI_GETWHEELSCROLLLINES, 0, ref lines, 0), "read scroll lines");

        return new MouseSettings
        {
            PointerSpeed = (int)speed,
            EnhancePointerPrecision = accel[2] != 0,
            // WHEEL_PAGESCROLL (uint.MaxValue) means one screen at a time.
            ScrollLines = lines == uint.MaxValue ? MouseSettings.ScrollOneScreen : (int)lines,
            SwapButtons = GetSystemMetrics(SM_SWAPBUTTON) != 0,
            DoubleClickTimeMs = (int)GetDoubleClickTime(),
        };
    }

    public void Apply(MouseSettings settings)
    {
        var errors = settings.Validate();
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(" ", errors), nameof(settings));

        Check(SystemParametersInfo(SPI_SETMOUSESPEED, 0, (IntPtr)settings.PointerSpeed, Persist), "set pointer speed");

        var accel = (int[])(settings.EnhancePointerPrecision ? PrecisionOn : PrecisionOff).Clone();
        Check(SystemParametersInfo(SPI_SETMOUSE, 0, accel, Persist), "set pointer precision");

        // -1 casts to uint.MaxValue (WHEEL_PAGESCROLL).
        Check(SystemParametersInfo(SPI_SETWHEELSCROLLLINES, unchecked((uint)settings.ScrollLines), IntPtr.Zero, Persist), "set scroll lines");

        Check(SystemParametersInfo(SPI_SETMOUSEBUTTONSWAP, settings.SwapButtons ? 1u : 0u, IntPtr.Zero, Persist), "set button swap");

        Check(SystemParametersInfo(SPI_SETDOUBLECLICKTIME, (uint)settings.DoubleClickTimeMs, IntPtr.Zero, Persist), "set double-click time");
    }

    private static void Check(bool ok, string action)
    {
        if (!ok)
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not {action}.");
    }
}
