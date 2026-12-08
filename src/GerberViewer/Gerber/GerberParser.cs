using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace GerberViewer.Gerber
{
    /// <summary>
    /// RS-274X (extended Gerber) parser. Produces flashes, strokes and regions in millimetres.
    /// Arcs are flattened to polylines.
    /// </summary>
    public sealed class GerberParser
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Regex WordRx = new Regex(@"([GDMXYIJ])([+-]?[0-9.]+)", RegexOptions.Compiled);
        static readonly Regex CommentRx = new Regex(@"^G0*4(\D|$)", RegexOptions.Compiled);

        // format
        int _xInt = 3, _xDec = 4, _yInt = 3, _yDec = 4;
        bool _trailingZerosOmitted;
        bool _incremental;
        double _unit = 1.0; // multiply file units by this to get mm

        // state
        readonly Dictionary<int, Aperture> _apertures = new Dictionary<int, Aperture>();
        readonly Dictionary<string, ApertureMacro> _macros = new Dictionary<string, ApertureMacro>(StringComparer.Ordinal);
        Aperture _current;
        double _x, _y;
        int _interp = 1;          // 1 linear, 2 cw, 3 ccw
        bool _multiQuadrant = true;
        bool _region;
        bool _dark = true;
        int _lastD = 2;
        StrokeItem _stroke;
        RegionItem _contour;

        // step & repeat
        int _srStart = -1, _srX = 1, _srY = 1;
        double _srI, _srJ;

        readonly GerberLayer _layer = new GerberLayer();

        public static GerberLayer Parse(string text, string name)
        {
            var p = new GerberParser();
            p._layer.Name = name;
            p.Run(text);
            return p._layer;
        }

        void Run(string text)
        {
            int i = 0, n = text.Length;
            var sb = new StringBuilder();
            while (i < n)
            {
                char c = text[i];
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '%')
                {
                    int end = text.IndexOf('%', i + 1);
                    if (end < 0) end = n;
                    string block = StripWs(text.Substring(i + 1, end - i - 1));
                    i = end + 1;
                    try { Extended(block); }
                    catch (Exception ex) { Warn("Bad extended command '" + Trunc(block) + "': " + ex.Message); }
                }
                else
                {
                    int end = text.IndexOf('*', i);
                    if (end < 0) end = n;
                    string word = text.Substring(i, end - i).Trim();
                    i = end + 1;
                    if (CommentRx.IsMatch(word)) continue;
                    word = StripWs(word);
                    if (word.Length == 0) continue;
                    try { Word(word); }
                    catch (Exception ex) { Warn("Bad command '" + Trunc(word) + "': " + ex.Message); }
                }
            }
            EndStroke();
            CloseContour();
            FinishStepRepeat();
        }

        static string StripWs(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s) if (!char.IsWhiteSpace(ch)) sb.Append(ch);
            return sb.ToString();
        }

        static string Trunc(string s) => s.Length > 60 ? s.Substring(0, 60) + "..." : s;
        void Warn(string w) { if (_layer.Warnings.Count < 50) _layer.Warnings.Add(w); }

        // ---------------------------------------------------------------- extended commands

        void Extended(string block)
        {
            if (block.StartsWith("AM", StringComparison.Ordinal))
            {
                var m = ApertureMacro.Parse(block);
                _macros[m.Name] = m;
                return;
            }
            foreach (var raw in block.Split('*'))
            {
                if (raw.Length < 2) continue;
                string cmd = raw.Substring(0, 2);
                string rest = raw.Substring(2);
                switch (cmd)
                {
                    case "FS": ParseFS(rest); break;
                    case "MO": _unit = rest.StartsWith("IN") ? 25.4 : 1.0; break;
                    case "AD": ParseAD(rest); break;
                    case "LP": EndStroke(); _dark = !rest.StartsWith("C"); break;
                    case "SR": ParseSR(rest); break;
                    default: break; // IP, OF, LN, TF, TA, TO, TD, LM, LR, LS... ignored
                }
            }
        }

        void ParseFS(string s)
        {
            _trailingZerosOmitted = s.StartsWith("T");
            _incremental = s.Length > 1 && s[1] == 'I';
            var mx = Regex.Match(s, @"X(\d)(\d)");
            var my = Regex.Match(s, @"Y(\d)(\d)");
            if (mx.Success) { _xInt = mx.Groups[1].Value[0] - '0'; _xDec = mx.Groups[2].Value[0] - '0'; }
            if (my.Success) { _yInt = my.Groups[1].Value[0] - '0'; _yDec = my.Groups[2].Value[0] - '0'; }
        }

        void ParseAD(string s)
        {
            // D<code><name>[,params]
            var m = Regex.Match(s, @"^D(\d+)([^,]+)(?:,(.*))?$");
            if (!m.Success) throw new FormatException("aperture definition");
            int code = int.Parse(m.Groups[1].Value, Inv);
            string type = m.Groups[2].Value;
            double[] prm = new double[0];
            if (m.Groups[3].Success && m.Groups[3].Value.Length > 0)
            {
                var parts = m.Groups[3].Value.Split('X');
                prm = new double[parts.Length];
                for (int k = 0; k < parts.Length; k++) prm[k] = double.Parse(parts[k], NumberStyles.Float, Inv);
            }
            var ap = new Aperture { Code = code };
            double u = _unit;
            switch (type)
            {
                case "C":
                    ap.Type = ApertureType.Circle;
                    ap.Params = prm;
                    ap.FlashGeometry = WithHole(new EllipseGeometry(new Point(0, 0), Get(prm, 0) * u / 2, Get(prm, 0) * u / 2), prm, 1);
                    ap.StrokeWidth = Get(prm, 0) * u;
                    break;
                case "R":
                    {
                        ap.Type = ApertureType.Rect;
                        double w = Get(prm, 0) * u, h = Get(prm, 1) * u;
                        ap.FlashGeometry = WithHole(new RectangleGeometry(new Rect(-w / 2, -h / 2, w, h)), prm, 2);
                        ap.StrokeWidth = Math.Min(w, h);
                        ap.Params = new[] { w, h };
                        break;
                    }
                case "O":
                    {
                        ap.Type = ApertureType.Obround;
                        double w = Get(prm, 0) * u, h = Get(prm, 1) * u;
                        double r = Math.Min(w, h) / 2;
                        ap.FlashGeometry = WithHole(new RectangleGeometry(new Rect(-w / 2, -h / 2, w, h), r, r), prm, 2);
                        ap.StrokeWidth = Math.Min(w, h);
                        ap.Params = new[] { w, h };
                        break;
                    }
                case "P":
                    {
                        ap.Type = ApertureType.Polygon;
                        double d = Get(prm, 0) * u;
                        int nv = Math.Max(3, (int)Get(prm, 1));
                        double rot = Get(prm, 2);
                        ap.FlashGeometry = WithHole(RegularPolygon(0, 0, d, nv, rot), prm, 3);
                        ap.StrokeWidth = d;
                        break;
                    }
                default:
                    if (_macros.TryGetValue(type, out var macro))
                    {
                        ap.Type = ApertureType.Macro;
                        ap.FlashGeometry = macro.Build(prm, u);
                        var b = ap.FlashGeometry.Bounds;
                        ap.StrokeWidth = b.IsEmpty ? 0 : Math.Min(b.Width, b.Height);
                    }
                    else
                    {
                        Warn("Unknown aperture type " + type);
                        ap.Type = ApertureType.Circle;
                        ap.FlashGeometry = Geometry.Empty;
                    }
                    break;
            }
            if (ap.FlashGeometry.CanFreeze) ap.FlashGeometry.Freeze();
            _apertures[code] = ap;
        }

        static double Get(double[] a, int i) => i < a.Length ? a[i] : 0;

        Geometry WithHole(Geometry g, double[] prm, int holeIndex)
        {
            double hole = Get(prm, holeIndex) * _unit;
            if (hole <= 0) return g;
            var h = new EllipseGeometry(new Point(0, 0), hole / 2, hole / 2);
            return Geometry.Combine(g, h, GeometryCombineMode.Exclude, null);
        }

        internal static Geometry RegularPolygon(double cx, double cy, double dia, int n, double rotDeg)
        {
            var sg = new StreamGeometry();
            using (var ctx = sg.Open())
            {
                for (int k = 0; k < n; k++)
                {
                    double a = (rotDeg + 360.0 * k / n) * Math.PI / 180;
                    var p = new Point(cx + dia / 2 * Math.Cos(a), cy + dia / 2 * Math.Sin(a));
                    if (k == 0) ctx.BeginFigure(p, true, true); else ctx.LineTo(p, false, false);
                }
            }
            return sg;
        }

        void ParseSR(string s)
        {
            FinishStepRepeat();
            int x = 1, y = 1; double i = 0, j = 0;
            foreach (Match m in Regex.Matches(s, @"([XYIJ])([0-9.+-]+)"))
            {
                double v = double.Parse(m.Groups[2].Value, NumberStyles.Float, Inv);
                switch (m.Groups[1].Value)
                {
                    case "X": x = (int)v; break;
                    case "Y": y = (int)v; break;
                    case "I": i = v * _unit; break;
                    case "J": j = v * _unit; break;
                }
            }
            if (x * y > 1)
            {
                EndStroke();
                _srStart = _layer.Items.Count; _srX = x; _srY = y; _srI = i; _srJ = j;
            }
        }

        void FinishStepRepeat()
        {
            if (_srStart < 0) return;
            EndStroke();
            var block = _layer.Items.GetRange(_srStart, _layer.Items.Count - _srStart);
            for (int ix = 0; ix < _srX; ix++)
                for (int iy = 0; iy < _srY; iy++)
                {
                    if (ix == 0 && iy == 0) continue;
                    double dx = ix * _srI, dy = iy * _srJ;
                    foreach (var it in block) _layer.Items.Add(Offset(it, dx, dy));
                }
            _srStart = -1;
        }

        static GItem Offset(GItem it, double dx, double dy)
        {
            switch (it)
            {
                case FlashItem f: return new FlashItem { Dark = f.Dark, Ap = f.Ap, P = new Point(f.P.X + dx, f.P.Y + dy) };
                case StrokeItem s:
                    {
                        var n = new StrokeItem { Dark = s.Dark, Ap = s.Ap };
                        foreach (var p in s.Pts) n.Pts.Add(new Point(p.X + dx, p.Y + dy));
                        return n;
                    }
                case RegionItem r:
                    {
                        var n = new RegionItem { Dark = r.Dark };
                        foreach (var p in r.Pts) n.Pts.Add(new Point(p.X + dx, p.Y + dy));
                        return n;
                    }
            }
            return it;
        }

        // ---------------------------------------------------------------- word commands

        void Word(string w)
        {
            string xs = null, ys = null, isv = null, js = null;
            int d = -1;
            foreach (Match m in WordRx.Matches(w))
            {
                string letter = m.Groups[1].Value, val = m.Groups[2].Value;
                switch (letter)
                {
                    case "G": G(int.Parse(val, Inv)); break;
                    case "M":
                        if (val == "02" || val == "2" || val == "00" || val == "0") { EndStroke(); CloseContour(); }
                        break;
                    case "X": xs = val; break;
                    case "Y": ys = val; break;
                    case "I": isv = val; break;
                    case "J": js = val; break;
                    case "D": d = int.Parse(val.Split('.')[0], Inv); break;
                }
            }

            if (d >= 10)
            {
                EndStroke();
                if (_apertures.TryGetValue(d, out var ap)) _current = ap;
                else { Warn("Undefined aperture D" + d); _current = null; }
                return;
            }

            bool hasCoord = xs != null || ys != null || isv != null || js != null;
            if (d < 0)
            {
                if (!hasCoord) return;
                d = _lastD; // deprecated modal D code
            }
            _lastD = d;

            double nx = xs != null ? Coord(xs, _xInt, _xDec) + (_incremental ? _x : 0) : _x;
            double ny = ys != null ? Coord(ys, _yInt, _yDec) + (_incremental ? _y : 0) : _y;
            double ci = isv != null ? Coord(isv, _xInt, _xDec) : 0;
            double cj = js != null ? Coord(js, _yInt, _yDec) : 0;

            switch (d)
            {
                case 1: Draw(nx, ny, ci, cj); break;
                case 2:
                    EndStroke();
                    if (_region) CloseContour();
                    break;
                case 3:
                    EndStroke();
                    if (_current != null && !_region)
                        _layer.Items.Add(new FlashItem { P = new Point(nx, ny), Ap = _current, Dark = _dark });
                    break;
            }
            _x = nx; _y = ny;
        }

        void G(int g)
        {
            switch (g)
            {
                case 1: _interp = 1; break;
                case 2: _interp = 2; break;
                case 3: _interp = 3; break;
                case 36: EndStroke(); _region = true; _contour = null; break;
                case 37: CloseContour(); _region = false; break;
                case 74: _multiQuadrant = false; break;
                case 75: _multiQuadrant = true; break;
                case 70: _unit = 25.4; break;
                case 71: _unit = 1.0; break;
                case 90: _incremental = false; break;
                case 91: _incremental = true; break;
            }
        }

        double Coord(string s, int intDigits, int decDigits)
        {
            double v;
            if (s.IndexOf('.') >= 0)
                v = double.Parse(s, NumberStyles.Float, Inv);
            else
            {
                bool neg = s.StartsWith("-");
                string digits = s.TrimStart('+', '-');
                if (_trailingZerosOmitted)
                {
                    int total = intDigits + decDigits;
                    if (digits.Length < total) digits = digits.PadRight(total, '0');
                }
                v = long.Parse(digits, Inv) / Math.Pow(10, decDigits);
                if (neg) v = -v;
            }
            return v * _unit;
        }

        void Draw(double nx, double ny, double ci, double cj)
        {
            var pts = new List<Point>();
            if (_interp == 1)
                pts.Add(new Point(nx, ny));
            else
                ArcPoints(_x, _y, nx, ny, ci, cj, _interp == 3, pts);

            if (_region)
            {
                if (_contour == null)
                {
                    _contour = new RegionItem { Dark = _dark };
                    _contour.Pts.Add(new Point(_x, _y));
                }
                _contour.Pts.AddRange(pts);
                return;
            }

            if (_current == null) return;
            if (_stroke == null || _stroke.Ap != _current || _stroke.Dark != _dark)
            {
                _stroke = new StrokeItem { Ap = _current, Dark = _dark };
                _stroke.Pts.Add(new Point(_x, _y));
                _layer.Items.Add(_stroke);
            }
            _stroke.Pts.AddRange(pts);
        }

        void EndStroke() { _stroke = null; }

        void CloseContour()
        {
            if (_contour != null && _contour.Pts.Count >= 3) _layer.Items.Add(_contour);
            _contour = null;
        }

        // ---------------------------------------------------------------- arcs

        void ArcPoints(double x0, double y0, double x1, double y1, double i, double j, bool ccw, List<Point> outPts)
        {
            double cx, cy;
            if (_multiQuadrant)
            {
                cx = x0 + i; cy = y0 + j;
            }
            else
            {
                // single quadrant: signs of I/J unknown, pick the centre that fits best with sweep <= 90 deg
                double best = double.MaxValue; cx = x0 + i; cy = y0 + j;
                foreach (var sx in new[] { 1, -1 })
                    foreach (var sy in new[] { 1, -1 })
                    {
                        double tx = x0 + sx * Math.Abs(i), ty = y0 + sy * Math.Abs(j);
                        double r0 = Math.Sqrt((x0 - tx) * (x0 - tx) + (y0 - ty) * (y0 - ty));
                        double r1 = Math.Sqrt((x1 - tx) * (x1 - tx) + (y1 - ty) * (y1 - ty));
                        double sweep = Sweep(Math.Atan2(y0 - ty, x0 - tx), Math.Atan2(y1 - ty, x1 - tx), ccw, false);
                        if (Math.Abs(sweep) > Math.PI / 2 + 1e-3) continue;
                        double err = Math.Abs(r0 - r1);
                        if (err < best) { best = err; cx = tx; cy = ty; }
                    }
            }

            double ra = Math.Sqrt((x0 - cx) * (x0 - cx) + (y0 - cy) * (y0 - cy));
            double rb = Math.Sqrt((x1 - cx) * (x1 - cx) + (y1 - cy) * (y1 - cy));
            double a0 = Math.Atan2(y0 - cy, x0 - cx);
            double a1 = Math.Atan2(y1 - cy, x1 - cx);
            double sw = Sweep(a0, a1, ccw, _multiQuadrant);
            AppendArc(cx, cy, ra, rb, a0, sw, outPts);
            outPts.Add(new Point(x1, y1));
        }

        static double Sweep(double a0, double a1, bool ccw, bool fullCircleIfEqual)
        {
            double sw = a1 - a0;
            const double eps = 1e-9;
            if (ccw)
            {
                while (sw < -eps) sw += 2 * Math.PI;
                if (Math.Abs(sw) <= eps && fullCircleIfEqual) sw = 2 * Math.PI;
            }
            else
            {
                while (sw > eps) sw -= 2 * Math.PI;
                if (Math.Abs(sw) <= eps && fullCircleIfEqual) sw = -2 * Math.PI;
            }
            return sw;
        }

        /// <summary>Adds intermediate arc points (excluding start and end).</summary>
        internal static void AppendArc(double cx, double cy, double ra, double rb, double a0, double sweep, List<Point> outPts)
        {
            double r = Math.Max(ra, rb);
            if (r < 1e-9) return;
            const double tol = 0.002; // mm chord error
            double step = 2 * Math.Acos(Math.Max(-1, Math.Min(1, 1 - tol / r)));
            step = Math.Max(Math.PI / 180, Math.Min(step, Math.PI / 18));
            int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(sweep) / step));
            for (int k = 1; k < n; k++)
            {
                double t = (double)k / n;
                double a = a0 + sweep * t;
                double rr = ra + (rb - ra) * t;
                outPts.Add(new Point(cx + rr * Math.Cos(a), cy + rr * Math.Sin(a)));
            }
        }
    }
}
