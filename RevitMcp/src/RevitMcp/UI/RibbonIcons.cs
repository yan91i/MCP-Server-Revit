using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RevitMcp.UI
{
    /// <summary>Ribbon icons drawn in code (no image files to deploy).</summary>
    public static class RibbonIcons
    {
        private static readonly Dictionary<string, ImageSource> Cache = new Dictionary<string, ImageSource>();

        private static ImageSource Render(string key, int size, Action<DrawingContext, double> draw)
        {
            key += "_" + size;
            if (Cache.TryGetValue(key, out var img)) return img;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) draw(dc, size);
            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();
            Cache[key] = bmp;
            return bmp;
        }

        private static SolidColorBrush Brush(byte r, byte g, byte b)
        {
            var br = new SolidColorBrush(Color.FromRgb(r, g, b));
            br.Freeze();
            return br;
        }

        /// <summary>Power symbol: green when the server is running, grey when stopped.</summary>
        public static ImageSource Power(bool on, int size) => Render(on ? "power_on" : "power_off", size, (dc, s) =>
        {
            var bg = on ? Brush(46, 125, 50) : Brush(117, 117, 117);
            var c = new Point(s / 2, s / 2);
            dc.DrawEllipse(bg, null, c, s / 2 - 0.5, s / 2 - 0.5);

            var pen = new Pen(Brushes.White, Math.Max(1.5, s / 10.0)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            double r = s * 0.27;
            // ring with a gap at the top
            var start = new Point(c.X + r * Math.Sin(-0.6), c.Y - r * Math.Cos(-0.6));
            var end = new Point(c.X + r * Math.Sin(0.6), c.Y - r * Math.Cos(0.6));
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(r, r), 0, true, SweepDirection.Counterclockwise, true, false);
            }
            geo.Freeze();
            dc.DrawGeometry(null, pen, geo);
            dc.DrawLine(pen, new Point(c.X, c.Y - r * 1.15), new Point(c.X, c.Y - r * 0.1));
        });

        /// <summary>List icon for the tools window.</summary>
        public static ImageSource ToolList(int size) => Render("tools", size, (dc, s) =>
        {
            var bg = Brush(21, 101, 192);
            dc.DrawRoundedRectangle(bg, null, new Rect(0.5, 0.5, s - 1, s - 1), s / 6.0, s / 6.0);
            var pen = new Pen(Brushes.White, Math.Max(1.2, s / 12.0)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            double left = s * 0.22, dotR = Math.Max(0.8, s / 22.0), x1 = s * 0.36, x2 = s * 0.80;
            for (int i = 0; i < 3; i++)
            {
                double y = s * (0.30 + 0.20 * i);
                dc.DrawEllipse(Brushes.White, null, new Point(left, y), dotR, dotR);
                dc.DrawLine(pen, new Point(x1, y), new Point(x2, y));
            }
        });
    }
}
