using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace GerberViewer.Gerber
{
    // All coordinates are in millimetres, Gerber orientation (Y axis points up).

    public enum ApertureType { Circle, Rect, Obround, Polygon, Macro }

    public sealed class Aperture
    {
        public int Code;
        public ApertureType Type;
        public double[] Params = new double[0];
        /// <summary>Shape of a flash, centred on the origin.</summary>
        public Geometry FlashGeometry;
        /// <summary>Width used when the aperture draws a line (circle diameter, or smallest side).</summary>
        public double StrokeWidth;
    }

    public abstract class GItem
    {
        public bool Dark = true;
    }

    public sealed class FlashItem : GItem
    {
        public Point P;
        public Aperture Ap;
    }

    public sealed class StrokeItem : GItem
    {
        public List<Point> Pts = new List<Point>();
        public Aperture Ap;
    }

    public sealed class RegionItem : GItem
    {
        public List<Point> Pts = new List<Point>();
    }

    public sealed class GerberLayer
    {
        public string Name;
        public List<GItem> Items = new List<GItem>();
        public List<string> Warnings = new List<string>();

        public Rect ComputeBounds()
        {
            Rect r = Rect.Empty;
            foreach (var it in Items)
            {
                if (!it.Dark) continue;
                switch (it)
                {
                    case FlashItem f:
                        if (f.Ap?.FlashGeometry != null)
                        {
                            var b = f.Ap.FlashGeometry.Bounds;
                            if (!b.IsEmpty) { b.Offset(f.P.X, f.P.Y); r.Union(b); }
                        }
                        break;
                    case StrokeItem s:
                        double hw = (s.Ap?.StrokeWidth ?? 0) / 2;
                        foreach (var p in s.Pts) r.Union(new Rect(p.X - hw, p.Y - hw, hw * 2, hw * 2));
                        break;
                    case RegionItem g:
                        foreach (var p in g.Pts) r.Union(p);
                        break;
                }
            }
            return r;
        }
    }

    public sealed class Drill
    {
        public Point P;
        public Point? End;     // set for slots / routed holes
        public double Dia;
        public bool Plated = true;
    }

    public sealed class DrillFile
    {
        public string Name;
        public bool Plated = true;
        public List<Drill> Holes = new List<Drill>();
        public List<string> Warnings = new List<string>();
    }
}
