using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace PcWorkbench.App.Services;

public enum TempLevel { Unknown, Normal, Warm, Hot }

/// <summary>Draws the tray icon: a rounded square coloured by temperature level, with the temperature on it.</summary>
public static class TrayIconRenderer
{
    public static Icon Render(string text, TempLevel level, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            Color back = level switch
            {
                TempLevel.Hot => Color.FromArgb(0xC4, 0x2B, 0x1C),
                TempLevel.Warm => Color.FromArgb(0xD8, 0x7A, 0x00),
                TempLevel.Normal => Color.FromArgb(0x1F, 0x7A, 0x3D),
                _ => Color.FromArgb(0x3A, 0x3A, 0x3A),
            };
            using (var path = RoundedRect(new RectangleF(0, 0, size - 1, size - 1), size / 5f))
            using (var brush = new SolidBrush(back))
                g.FillPath(brush, path);

            float fontSize = text.Length >= 3 || !text.All(char.IsDigit) ? size * 0.42f : size * 0.56f;
            using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat(StringFormatFlags.NoWrap) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, font, Brushes.White, new RectangleF(-1, 1, size + 2, size), format);
        }

        IntPtr handle = bmp.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone(); // clone owns its own copy
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);
}
