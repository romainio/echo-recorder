using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Echo.App;

/// <summary>
/// Tray icon variants. While a recording runs the icon carries a red dot, so "is Echo
/// recording right now?" is answered by a glance at the clock area, with every window hidden.
/// </summary>
internal static class TrayIcons
{
    /// <summary>The icon with a red recording dot in its bottom-right corner, or null when it
    /// cannot be drawn (the caller then keeps the plain icon).</summary>
    public static Icon? WithRecordingDot(Icon baseIcon)
    {
        const int size = 32, dot = 17;
        try
        {
            using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (var sized = new Icon(baseIcon, size, size))
                    g.DrawIcon(sized, new Rectangle(0, 0, size, size));
                var ring = new Rectangle(size - dot, size - dot, dot, dot);
                using (var white = new SolidBrush(Color.White)) g.FillEllipse(white, ring);
                ring.Inflate(-2, -2);
                using (var red = new SolidBrush(Color.FromArgb(0xE5, 0x48, 0x4D))) g.FillEllipse(red, ring);
            }
            var h = bmp.GetHicon();
            try
            {
                using var tmp = Icon.FromHandle(h);
                return (Icon)tmp.Clone();   // owns its own copy; the GDI handle is released below
            }
            finally { Native.DestroyIcon(h); }
        }
        catch (Exception ex)
        {
            Log.Error("tray recording icon", ex);
            return null;
        }
    }
}
