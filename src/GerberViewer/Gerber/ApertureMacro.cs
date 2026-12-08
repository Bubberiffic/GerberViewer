using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace GerberViewer.Gerber
{
    /// <summary>Aperture macro (%AM...%) definition and evaluator.</summary>
    public sealed class ApertureMacro
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public string Name;
        readonly List<string> _statements = new List<string>();

        public static ApertureMacro Parse(string block)
        {
            var parts = block.Split('*');
            var m = new ApertureMacro { Name = parts[0].Substring(2) };
            for (int i = 1; i < parts.Length; i++)
            {
                string s = parts[i];
                if (s.Length == 0) continue;
                if (s.StartsWith("0") && (s.Length == 1 || !char.IsDigit(s[1]) && s[1] != ',' && s[1] != '.')) continue; // comment
                if (s == "0") continue;
                m._statements.Add(s);
            }
            return m;
        }

        /// <summary>Builds the flash geometry (mm). unit converts file units to mm.</summary>
        public Geometry Build(double[] args, double unit)
        {
            var vars = new Dictionary<int, double>();
            for (int i = 0; i < args.Length; i++) vars[i + 1] = args[i];

            Geometry result = null;
            foreach (var st in _statements)
            {
                if (st.StartsWith("$"))
                {
                    int eq = st.IndexOf('=');
                    if (eq > 0)
                    {
                        int idx = int.Parse(st.Substring(1, eq - 1), Inv);
                        vars[idx] = Expr.Eval(st.Substring(eq + 1), vars);
                    }
                    continue;
                }
                var fields = st.Split(',');
                int code = (int)Expr.Eval(fields[0], vars);
                var a = new double[fields.Length - 1];
                for (int i = 1; i < fields.Length; i++) a[i - 1] = fields[i].Length == 0 ? 0 : Expr.Eval(fields[i], vars);

                bool on;
                Geometry g = Primitive(code, a, unit, out on);
                if (g == null) continue;
                if (result == null)
                {
                    if (on) result = g;
                }
                else
                {
                    result = Geometry.Combine(result, g, on ? GeometryCombineMode.Union : GeometryCombineMode.Exclude, null, 0.0005, ToleranceType.Absolute);
                }
            }
            return result ?? Geometry.Empty;
        }

        static double A(double[] a, int i) => i < a.Length ? a[i] : 0;

        static Geometry Primitive(int code, double[] a, double u, out bool on)
        {
            on = A(a, 0) != 0;
            switch (code)
            {
                case 1: // circle: exp, dia, cx, cy, rot
                    {
                        double d = A(a, 1) * u;
                        var c = Rot(new Point(A(a, 2) * u, A(a, 3) * u), A(a, 4));
                        return new EllipseGeometry(c, d / 2, d / 2);
                    }
                case 2:
                case 20: // vector line: exp, width, x1, y1, x2, y2, rot
                    {
                        double w = A(a, 1) * u;
                        var p1 = new Point(A(a, 2) * u, A(a, 3) * u);
                        var p2 = new Point(A(a, 4) * u, A(a, 5) * u);
                        var dv = p2 - p1;
                        if (dv.Length < 1e-12) return null;
                        dv.Normalize();
                        var nrm = new Vector(-dv.Y, dv.X) * (w / 2);
                        return Poly(new[] { p1 + nrm, p2 + nrm, p2 - nrm, p1 - nrm }, A(a, 6));
                    }
                case 21: // center line: exp, w, h, cx, cy, rot
                    {
                        double w = A(a, 1) * u, h = A(a, 2) * u, cx = A(a, 3) * u, cy = A(a, 4) * u;
                        return Poly(new[] {
                            new Point(cx - w / 2, cy - h / 2), new Point(cx + w / 2, cy - h / 2),
                            new Point(cx + w / 2, cy + h / 2), new Point(cx - w / 2, cy + h / 2) }, A(a, 5));
                    }
                case 22: // lower-left line: exp, w, h, x, y, rot
                    {
                        double w = A(a, 1) * u, h = A(a, 2) * u, x = A(a, 3) * u, y = A(a, 4) * u;
                        return Poly(new[] { new Point(x, y), new Point(x + w, y), new Point(x + w, y + h), new Point(x, y + h) }, A(a, 5));
                    }
                case 4: // outline: exp, n, x0, y0, ... xn, yn, rot
                    {
                        int n = (int)A(a, 1);
                        var pts = new List<Point>();
                        for (int k = 0; k <= n; k++) pts.Add(new Point(A(a, 2 + 2 * k) * u, A(a, 3 + 2 * k) * u));
                        double rot = A(a, 4 + 2 * n);
                        return Poly(pts.ToArray(), rot);
                    }
                case 5: // polygon: exp, n, cx, cy, dia, rot
                    {
                        int n = Math.Max(3, (int)A(a, 1));
                        var c = Rot(new Point(A(a, 2) * u, A(a, 3) * u), A(a, 5));
                        return GerberParser.RegularPolygon(c.X, c.Y, A(a, 4) * u, n, A(a, 5));
                    }
                case 6: // moire: cx, cy, outer dia, thickness, gap, rings, cross thickness, cross length, rot
                    {
                        on = true;
                        double cx = A(a, 0) * u, cy = A(a, 1) * u, od = A(a, 2) * u, th = A(a, 3) * u, gap = A(a, 4) * u;
                        int rings = (int)A(a, 5);
                        double ct = A(a, 6) * u, cl = A(a, 7) * u, rot = A(a, 8);
                        Geometry g = null;
                        double d = od;
                        for (int k = 0; k < rings && d > 0; k++)
                        {
                            Geometry ring = new EllipseGeometry(new Point(cx, cy), d / 2, d / 2);
                            double id = d - 2 * th;
                            if (id > 0) ring = Geometry.Combine(ring, new EllipseGeometry(new Point(cx, cy), id / 2, id / 2), GeometryCombineMode.Exclude, null);
                            g = g == null ? ring : Geometry.Combine(g, ring, GeometryCombineMode.Union, null);
                            d = id - 2 * gap;
                        }
                        var h = Poly(new[] { new Point(cx - cl / 2, cy - ct / 2), new Point(cx + cl / 2, cy - ct / 2), new Point(cx + cl / 2, cy + ct / 2), new Point(cx - cl / 2, cy + ct / 2) }, 0);
                        var v = Poly(new[] { new Point(cx - ct / 2, cy - cl / 2), new Point(cx + ct / 2, cy - cl / 2), new Point(cx + ct / 2, cy + cl / 2), new Point(cx - ct / 2, cy + cl / 2) }, 0);
                        g = g == null ? h : Geometry.Combine(g, h, GeometryCombineMode.Union, null);
                        g = Geometry.Combine(g, v, GeometryCombineMode.Union, null);
                        if (rot != 0) g.Transform = new RotateTransform(rot);
                        return g;
                    }
                case 7: // thermal: cx, cy, outer dia, inner dia, gap, rot
                    {
                        on = true;
                        double cx = A(a, 0) * u, cy = A(a, 1) * u, od = A(a, 2) * u, id = A(a, 3) * u, gap = A(a, 4) * u, rot = A(a, 5);
                        Geometry g = new EllipseGeometry(new Point(cx, cy), od / 2, od / 2);
                        g = Geometry.Combine(g, new EllipseGeometry(new Point(cx, cy), id / 2, id / 2), GeometryCombineMode.Exclude, null);
                        var h = Poly(new[] { new Point(cx - od, cy - gap / 2), new Point(cx + od, cy - gap / 2), new Point(cx + od, cy + gap / 2), new Point(cx - od, cy + gap / 2) }, 0);
                        var v = Poly(new[] { new Point(cx - gap / 2, cy - od), new Point(cx + gap / 2, cy - od), new Point(cx + gap / 2, cy + od), new Point(cx - gap / 2, cy + od) }, 0);
                        g = Geometry.Combine(g, h, GeometryCombineMode.Exclude, null);
                        g = Geometry.Combine(g, v, GeometryCombineMode.Exclude, null);
                        if (rot != 0) g = Geometry.Combine(g, Geometry.Empty, GeometryCombineMode.Union, new RotateTransform(rot));
                        return g;
                    }
                default:
                    return null;
            }
        }

        static Point Rot(Point p, double deg)
        {
            if (deg == 0) return p;
            double r = deg * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            return new Point(p.X * c - p.Y * s, p.X * s + p.Y * c);
        }

        static Geometry Poly(Point[] pts, double rotDeg)
        {
            var sg = new StreamGeometry { FillRule = FillRule.Nonzero };
            using (var ctx = sg.Open())
            {
                ctx.BeginFigure(Rot(pts[0], rotDeg), true, true);
                for (int i = 1; i < pts.Length; i++) ctx.LineTo(Rot(pts[i], rotDeg), false, false);
            }
            return sg;
        }

        /// <summary>Tiny arithmetic evaluator for macro expressions (+ - x / parentheses, $n variables).</summary>
        static class Expr
        {
            public static double Eval(string s, Dictionary<int, double> vars)
            {
                int pos = 0;
                double v = ParseSum(s, ref pos, vars);
                return v;
            }

            static double ParseSum(string s, ref int p, Dictionary<int, double> vars)
            {
                double v = ParseProd(s, ref p, vars);
                while (p < s.Length && (s[p] == '+' || s[p] == '-'))
                {
                    char op = s[p++];
                    double r = ParseProd(s, ref p, vars);
                    v = op == '+' ? v + r : v - r;
                }
                return v;
            }

            static double ParseProd(string s, ref int p, Dictionary<int, double> vars)
            {
                double v = ParseUnary(s, ref p, vars);
                while (p < s.Length && (s[p] == 'x' || s[p] == 'X' || s[p] == '/'))
                {
                    char op = s[p++];
                    double r = ParseUnary(s, ref p, vars);
                    v = op == '/' ? (r == 0 ? 0 : v / r) : v * r;
                }
                return v;
            }

            static double ParseUnary(string s, ref int p, Dictionary<int, double> vars)
            {
                if (p < s.Length && s[p] == '-') { p++; return -ParseUnary(s, ref p, vars); }
                if (p < s.Length && s[p] == '+') { p++; return ParseUnary(s, ref p, vars); }
                return ParseAtom(s, ref p, vars);
            }

            static double ParseAtom(string s, ref int p, Dictionary<int, double> vars)
            {
                if (p >= s.Length) return 0;
                if (s[p] == '(')
                {
                    p++;
                    double v = ParseSum(s, ref p, vars);
                    if (p < s.Length && s[p] == ')') p++;
                    return v;
                }
                if (s[p] == '$')
                {
                    p++;
                    int st = p;
                    while (p < s.Length && char.IsDigit(s[p])) p++;
                    int idx = int.Parse(s.Substring(st, p - st), Inv);
                    return vars.TryGetValue(idx, out var v) ? v : 0;
                }
                int start = p;
                while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
                if (p == start) { p++; return 0; }
                return double.Parse(s.Substring(start, p - start), NumberStyles.Float, Inv);
            }
        }
    }
}
