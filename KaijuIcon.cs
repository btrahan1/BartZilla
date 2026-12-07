using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BartZilla;

/// <summary>Generates the BartZilla kaiju icon at runtime (no external assets needed).</summary>
public static class KaijuIcon
{
    private static Icon? _cached;

    public static Icon Create()
    {
        if (_cached != null) return _cached;
        try
        {
            using var bmp = DrawKaiju(64);
            IntPtr hicon = bmp.GetHicon();
            try
            {
                using var tmp = Icon.FromHandle(hicon);
                _cached = (Icon)tmp.Clone();
            }
            finally
            {
                DestroyIcon(hicon);
            }
            return _cached!;
        }
        catch
        {
            return SystemIcons.Application;
        }
    }

    public static Bitmap DrawKaiju(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        float s = size / 64f;
        float Scale(float v) => v * s;

        // Back spikes
        using var spikeBrush = new SolidBrush(Color.FromArgb(46, 160, 67));
        Point[] spike1 = { new((int)Scale(6), (int)Scale(26)), new((int)Scale(14), (int)Scale(6)), new((int)Scale(20), (int)Scale(24)) };
        Point[] spike2 = { new((int)Scale(18), (int)Scale(20)), new((int)Scale(28), (int)Scale(2)), new((int)Scale(36), (int)Scale(18)) };
        Point[] spike3 = { new((int)Scale(34), (int)Scale(18)), new((int)Scale(44), (int)Scale(6)), new((int)Scale(52), (int)Scale(26)) };
        g.FillPolygon(spikeBrush, spike1);
        g.FillPolygon(spikeBrush, spike2);
        g.FillPolygon(spikeBrush, spike3);

        // Head
        using var headBrush = new SolidBrush(Color.FromArgb(63, 185, 80));
        var headRect = new RectangleF(Scale(8), Scale(16), Scale(48), Scale(40));
        g.FillEllipse(headBrush, headRect);

        // Belly / jaw lighter area
        using var jawBrush = new SolidBrush(Color.FromArgb(126, 217, 87));
        var jawRect = new RectangleF(Scale(18), Scale(36), Scale(28), Scale(18));
        g.FillEllipse(jawBrush, jawRect);

        // Eyes
        using var whiteBrush = new SolidBrush(Color.White);
        using var pupilBrush = new SolidBrush(Color.FromArgb(20, 24, 31));
        g.FillEllipse(whiteBrush, Scale(18), Scale(26), Scale(11), Scale(13));
        g.FillEllipse(whiteBrush, Scale(35), Scale(26), Scale(11), Scale(13));
        g.FillEllipse(pupilBrush, Scale(22), Scale(30), Scale(5), Scale(6));
        g.FillEllipse(pupilBrush, Scale(39), Scale(30), Scale(5), Scale(6));

        // Fierce brows
        using var pen = new Pen(Color.FromArgb(30, 90, 40), Scale(3)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, Scale(17), Scale(24), Scale(28), Scale(27));
        g.DrawLine(pen, Scale(47), Scale(24), Scale(36), Scale(27));

        // Mouth with teeth
        using var mouthPen = new Pen(Color.FromArgb(30, 90, 40), Scale(2.5f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(mouthPen, Scale(22), Scale(38), Scale(20), Scale(12), 20, 140);
        using var toothBrush = new SolidBrush(Color.White);
        g.FillPolygon(toothBrush, new[] { new Point((int)Scale(26), (int)Scale(43)), new Point((int)Scale(29), (int)Scale(43)), new Point((int)Scale(27.5f), (int)Scale(47)) });
        g.FillPolygon(toothBrush, new[] { new Point((int)Scale(35), (int)Scale(43)), new Point((int)Scale(38), (int)Scale(43)), new Point((int)Scale(36.5f), (int)Scale(47)) });

        return bmp;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}