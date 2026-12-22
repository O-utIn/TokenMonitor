using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TokenMonitor;

public static class IconHelper
{
    public static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(System.Drawing.Color.Transparent);

            // Outer rounded badge
            using var bgBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                new Rectangle(0, 0, 32, 32),
                System.Drawing.Color.FromArgb(255, 59, 130, 246),
                System.Drawing.Color.FromArgb(255, 79, 70, 229),
                45f);
            g.FillEllipse(bgBrush, 2, 2, 28, 28);

            // Inner gauge arc
            using var arcPen = new System.Drawing.Pen(System.Drawing.Color.White, 2.6f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawArc(arcPen, 7, 7, 18, 18, 140, 260);

            // Needle
            using var needlePen = new System.Drawing.Pen(System.Drawing.Color.White, 2.2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            g.DrawLine(needlePen, 16, 16, 22, 11);
            g.FillEllipse(System.Drawing.Brushes.White, 14, 14, 4, 4);
        }

        return Icon.FromHandle(bmp.GetHicon());
    }

    public static ImageSource CreateWindowIcon()
    {
        using var icon = CreateTrayIcon();
        return System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle,
            System.Windows.Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
    }
}
