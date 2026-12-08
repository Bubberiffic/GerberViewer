using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GerberViewer.Gerber;

namespace GerberViewer.Render
{
    /// <summary>Pixel grid that maps board millimetres to an image (row 0 = top of board).</summary>
    public sealed class RasterSpec
    {
        public double MinX, MaxY, Scale; // Scale = pixels per mm
        public int Width, Height;

        public static RasterSpec For(Rect boundsMm, int maxPixels)
        {
            var r = boundsMm;
            r.Inflate(0.6, 0.6);
            double scale = Math.Min(40.0, maxPixels / Math.Max(r.Width, r.Height));
            return new RasterSpec
            {
                MinX = r.Left,
                MaxY = r.Bottom,
                Scale = scale,
                Width = Math.Max(1, (int)Math.Ceiling(r.Width * scale)),
                Height = Math.Max(1, (int)Math.Ceiling(r.Height * scale)),
            };
        }

        public Matrix ToPixels => new Matrix(Scale, 0, 0, -Scale, -MinX * Scale, MaxY * Scale);
        public double WidthMm => Width / Scale;
        public double HeightMm => Height / Scale;
    }

    /// <summary>Renders layers into 8-bit coverage masks (0 = empty, 255 = covered).</summary>
    public static class Rasterizer
    {
        static readonly Brush On = Brushes.White;
        static readonly Brush Off = Brushes.Black;

        public static byte[] Layer(GerberLayer layer, RasterSpec spec)
        {
            if (layer == null) return null;
            return Draw(spec, dc =>
            {
                var penCache = new Dictionary<(double, bool), Pen>();
                foreach (var it in layer.Items)
                {
                    var brush = it.Dark ? On : Off;
                    switch (it)
                    {
                        case FlashItem f:
                            if (f.Ap?.FlashGeometry == null || f.Ap.FlashGeometry.IsEmpty()) break;
                            dc.PushTransform(new TranslateTransform(f.P.X, f.P.Y));
                            dc.DrawGeometry(brush, null, f.Ap.FlashGeometry);
                            dc.Pop();
                            break;
                        case StrokeItem s:
                            DrawStroke(dc, s, brush, penCache, spec);
                            break;
                        case RegionItem r:
                            dc.DrawGeometry(brush, null, Polygon(r.Pts, FillRule.EvenOdd));
                            break;
                    }
                }
            });
        }

        static void DrawStroke(DrawingContext dc, StrokeItem s, Brush brush, Dictionary<(double, bool), Pen> cache, RasterSpec spec)
        {
            var ap = s.Ap;
            if (ap == null) return;
            if (ap.Type == ApertureType.Rect && ap.Params.Length >= 2)
            {
                // rectangular aperture: Minkowski sum of each segment with the rectangle
                double hw = ap.Params[0] / 2, hh = ap.Params[1] / 2;
                for (int i = 1; i < s.Pts.Count; i++)
                {
                    var a = s.Pts[i - 1]; var b = s.Pts[i];
                    var pts = new List<Point>
                    {
                        new Point(a.X - hw, a.Y - hh), new Point(a.X + hw, a.Y - hh), new Point(a.X + hw, a.Y + hh), new Point(a.X - hw, a.Y + hh),
                        new Point(b.X - hw, b.Y - hh), new Point(b.X + hw, b.Y - hh), new Point(b.X + hw, b.Y + hh), new Point(b.X - hw, b.Y + hh),
                    };
                    dc.DrawGeometry(brush, null, Polygon(ConvexHull(pts), FillRule.Nonzero));
                }
                return;
            }
            double w = Math.Max(ap.StrokeWidth, 1.0 / spec.Scale); // at least one pixel wide
            var key = (w, brush == On);
            if (!cache.TryGetValue(key, out var pen))
            {
                pen = new Pen(brush, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
                pen.Freeze();
                cache[key] = pen;
            }
            if (s.Pts.Count == 1 || (s.Pts.Count == 2 && (s.Pts[0] - s.Pts[1]).Length < 1e-9))
            {
                dc.DrawEllipse(brush, null, s.Pts[0], w / 2, w / 2);
                return;
            }
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(s.Pts[0], false, false);
                for (int i = 1; i < s.Pts.Count; i++) ctx.LineTo(s.Pts[i], true, true);
            }
            sg.Freeze();
            dc.DrawGeometry(null, pen, sg);
        }

        public static Geometry Polygon(IList<Point> pts, FillRule rule)
        {
            var sg = new StreamGeometry { FillRule = rule };
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(pts[0], true, true);
                for (int i = 1; i < pts.Count; i++) ctx.LineTo(pts[i], false, false);
            }
            sg.Freeze();
            return sg;
        }

        public static Geometry Loops(IList<List<Point>> loops)
        {
            var sg = new StreamGeometry { FillRule = FillRule.EvenOdd };
            using (var ctx = sg.Open())
            {
                foreach (var l in loops)
                {
                    ctx.BeginFigure(l[0], true, true);
                    for (int i = 1; i < l.Count; i++) ctx.LineTo(l[i], false, false);
                }
            }
            sg.Freeze();
            return sg;
        }

        public static byte[] BoardMask(Board b, RasterSpec spec)
            => Draw(spec, dc => dc.DrawGeometry(On, null, Loops(b.Loops)));

        public static byte[] Drills(Board b, RasterSpec spec, bool platedOnly = false)
        {
            return Draw(spec, dc =>
            {
                foreach (var h in b.AllHoles)
                {
                    if (platedOnly && !h.Plated) continue;
                    if (h.End is Point e)
                    {
                        var pen = new Pen(On, h.Dia) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                        dc.DrawLine(pen, h.P, e);
                    }
                    else dc.DrawEllipse(On, null, h.P, h.Dia / 2, h.Dia / 2);
                }
            });
        }

        static byte[] Draw(RasterSpec spec, Action<DrawingContext> body)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Off, null, new Rect(0, 0, spec.Width, spec.Height));
                dc.PushTransform(new MatrixTransform(spec.ToPixels));
                body(dc);
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(spec.Width, spec.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            var px = new byte[spec.Width * spec.Height * 4];
            rtb.CopyPixels(px, spec.Width * 4, 0);
            var mask = new byte[spec.Width * spec.Height];
            for (int i = 0, j = 0; i < mask.Length; i++, j += 4) mask[i] = px[j + 2];
            return mask;
        }

        static List<Point> ConvexHull(List<Point> pts)
        {
            pts.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
            var h = new List<Point>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = h.Count;
                foreach (var p in pass == 0 ? pts : ReverseOf(pts))
                {
                    while (h.Count >= start + 2 && Cross(h[h.Count - 2], h[h.Count - 1], p) <= 0) h.RemoveAt(h.Count - 1);
                    h.Add(p);
                }
                h.RemoveAt(h.Count - 1);
            }
            return h;
        }

        static IEnumerable<Point> ReverseOf(List<Point> l) { for (int i = l.Count - 1; i >= 0; i--) yield return l[i]; }
        static double Cross(Point o, Point a, Point b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
    }
}
