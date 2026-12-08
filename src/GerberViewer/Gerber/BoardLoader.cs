using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;

namespace GerberViewer.Gerber
{
    public enum LayerKind
    {
        Unknown, TopCopper, BottomCopper, TopMask, BottomMask, TopSilk, BottomSilk,
        TopPaste, BottomPaste, Outline, InnerCopper, Drill, Other
    }

    public sealed class Board
    {
        public string SourceName;
        public GerberLayer TopCopper, BottomCopper, TopMask, BottomMask, TopSilk, BottomSilk, Outline;
        public List<DrillFile> Drills = new List<DrillFile>();
        public List<(string file, LayerKind kind)> Files = new List<(string, LayerKind)>();
        public List<string> Warnings = new List<string>();

        /// <summary>Closed outline loops in mm. Index 0 is the outer board edge.</summary>
        public List<List<Point>> Loops = new List<List<Point>>();
        public Rect Bounds;
        public bool OutlineFromFile;

        public IEnumerable<Drill> AllHoles => Drills.SelectMany(d => d.Holes);
    }

    public static class BoardLoader
    {
        public static Board LoadPath(string path)
        {
            var files = new List<(string name, string text)>();
            if (Directory.Exists(path))
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    if (new FileInfo(f).Length > 64 * 1024 * 1024) continue;
                    files.Add((Path.GetFileName(f), ReadText(File.ReadAllBytes(f))));
                }
            }
            else if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                using (var za = ZipFile.OpenRead(path))
                {
                    foreach (var e in za.Entries)
                    {
                        if (e.Length == 0 || e.FullName.EndsWith("/")) continue;
                        if (e.Length > 64 * 1024 * 1024) continue;
                        using (var s = e.Open())
                        using (var ms = new MemoryStream())
                        {
                            s.CopyTo(ms);
                            files.Add((e.Name, ReadText(ms.ToArray())));
                        }
                    }
                }
            }
            else
            {
                files.Add((Path.GetFileName(path), ReadText(File.ReadAllBytes(path))));
            }
            var b = Build(files);
            b.SourceName = Path.GetFileName(path.TrimEnd('\\', '/'));
            return b;
        }

        public static Board LoadFiles(IEnumerable<string> paths)
        {
            var files = paths.Select(p => (Path.GetFileName(p), ReadText(File.ReadAllBytes(p)))).ToList();
            var b = Build(files);
            b.SourceName = files.Count == 1 ? files[0].Item1 : files.Count + " files";
            return b;
        }

        static string ReadText(byte[] data) => Encoding.UTF8.GetString(data);

        static Board Build(List<(string name, string text)> files)
        {
            var b = new Board();
            foreach (var (name, text) in files)
            {
                var kind = Classify(name, text);
                b.Files.Add((name, kind));
                try
                {
                    if (kind == LayerKind.Drill)
                    {
                        var df = ExcellonParser.Parse(text, name);
                        b.Drills.Add(df);
                        foreach (var w in df.Warnings) b.Warnings.Add(name + ": " + w);
                        continue;
                    }
                    if (kind == LayerKind.Unknown || kind == LayerKind.Other || kind == LayerKind.InnerCopper
                        || kind == LayerKind.TopPaste || kind == LayerKind.BottomPaste) continue;

                    var layer = GerberParser.Parse(text, name);
                    foreach (var w in layer.Warnings.Take(5)) b.Warnings.Add(name + ": " + w);
                    switch (kind)
                    {
                        case LayerKind.TopCopper: b.TopCopper = layer; break;
                        case LayerKind.BottomCopper: b.BottomCopper = layer; break;
                        case LayerKind.TopMask: b.TopMask = layer; break;
                        case LayerKind.BottomMask: b.BottomMask = layer; break;
                        case LayerKind.TopSilk: b.TopSilk = layer; break;
                        case LayerKind.BottomSilk: b.BottomSilk = layer; break;
                        case LayerKind.Outline: b.Outline = layer; break;
                    }
                }
                catch (Exception ex)
                {
                    b.Warnings.Add(name + ": failed to parse (" + ex.Message + ")");
                }
            }
            BuildOutline(b);
            return b;
        }

        // ------------------------------------------------------------------ classification

        public static LayerKind Classify(string name, string text)
        {
            string n = name.ToLowerInvariant();
            string ext = Path.GetExtension(n);
            bool isGerber = text.Contains("%FS") || text.Contains("%MO");

            if (!isGerber)
            {
                if (ExcellonParser.LooksLikeExcellon(text)) return LayerKind.Drill;
                return LayerKind.Unknown;
            }

            // X2 file attributes
            int ff = text.IndexOf("%TF.FileFunction,", StringComparison.Ordinal);
            if (ff >= 0)
            {
                int end = text.IndexOf('*', ff);
                string f = end > ff ? text.Substring(ff + 17, end - ff - 17) : "";
                if (f.StartsWith("Copper"))
                {
                    if (f.Contains("Top")) return LayerKind.TopCopper;
                    if (f.Contains("Bot")) return LayerKind.BottomCopper;
                    return LayerKind.InnerCopper;
                }
                if (f.StartsWith("Soldermask")) return f.Contains("Bot") ? LayerKind.BottomMask : LayerKind.TopMask;
                if (f.StartsWith("Legend")) return f.Contains("Bot") ? LayerKind.BottomSilk : LayerKind.TopSilk;
                if (f.StartsWith("Paste")) return f.Contains("Bot") ? LayerKind.BottomPaste : LayerKind.TopPaste;
                if (f.StartsWith("Profile")) return LayerKind.Outline;
            }

            switch (ext)
            {
                case ".gtl": case ".cmp": case ".top": return LayerKind.TopCopper;
                case ".gbl": case ".sol": case ".bot": return LayerKind.BottomCopper;
                case ".gts": case ".stc": case ".smt": return LayerKind.TopMask;
                case ".gbs": case ".sts": case ".smb": return LayerKind.BottomMask;
                case ".gto": case ".plc": case ".sst": return LayerKind.TopSilk;
                case ".gbo": case ".pls": case ".ssb": return LayerKind.BottomSilk;
                case ".gtp": case ".crc": return LayerKind.TopPaste;
                case ".gbp": case ".crs": return LayerKind.BottomPaste;
                case ".gko": case ".gm1": case ".gml": case ".oln": case ".gmo": case ".gm": case ".outline": case ".boardoutline": return LayerKind.Outline;
            }
            if (ext.Length == 4 && ext.StartsWith(".g") && char.IsDigit(ext[2]) && ext[3] == 'l') return LayerKind.InnerCopper; // .g2l etc

            string s = n.Replace("-", "_").Replace(" ", "_").Replace(".", "_");
            if (Has(s, "edge_cuts", "outline", "profile", "boardoutline", "board_outline", "mechanical1")) return LayerKind.Outline;
            bool top = Has(s, "f_", "top", "front", "_f_", "component");
            bool bot = Has(s, "b_", "bottom", "bot", "back", "solder_side");
            if (Has(s, "mask")) return bot && !Has(s, "top") ? LayerKind.BottomMask : LayerKind.TopMask;
            if (Has(s, "silk", "legend", "overlay")) return bot && !Has(s, "top") ? LayerKind.BottomSilk : LayerKind.TopSilk;
            if (Has(s, "paste")) return bot && !Has(s, "top") ? LayerKind.BottomPaste : LayerKind.TopPaste;
            if (Has(s, "cu", "copper", "signal", "layer"))
            {
                if (top && !Has(s, "bottom")) return LayerKind.TopCopper;
                if (bot) return LayerKind.BottomCopper;
            }
            return LayerKind.Other;
        }

        static bool Has(string s, params string[] keys) => keys.Any(k => s.Contains(k));

        // ------------------------------------------------------------------ outline

        static void BuildOutline(Board b)
        {
            var polylines = new List<List<Point>>();
            if (b.Outline != null)
            {
                foreach (var it in b.Outline.Items)
                {
                    if (it is StrokeItem s && s.Pts.Count >= 2) polylines.Add(new List<Point>(s.Pts));
                    else if (it is RegionItem r && r.Pts.Count >= 3) polylines.Add(new List<Point>(r.Pts));
                }
            }

            var loops = ChainLoops(polylines, 0.05);
            loops = loops.Where(l => Math.Abs(Area(l)) > 1.0).OrderByDescending(l => Math.Abs(Area(l))).ToList();

            if (loops.Count > 0)
            {
                // keep loops that lie inside the outer loop (cut-outs); drop stray ones
                var outer = loops[0];
                var ob = BoundsOf(outer);
                b.Loops.Add(outer);
                foreach (var l in loops.Skip(1))
                {
                    var lb = BoundsOf(l);
                    if (ob.Contains(lb)) b.Loops.Add(l);
                }
                b.Bounds = ob;
                b.OutlineFromFile = true;
            }
            else
            {
                Rect r = Rect.Empty;
                foreach (var l in new[] { b.Outline, b.TopCopper, b.BottomCopper, b.TopMask, b.BottomMask })
                    if (l != null) r.Union(l.ComputeBounds());
                foreach (var h in b.AllHoles) r.Union(new Rect(h.P.X - h.Dia / 2, h.P.Y - h.Dia / 2, h.Dia, h.Dia));
                if (r.IsEmpty) r = new Rect(0, 0, 50, 50);
                r.Inflate(1, 1);
                b.Bounds = r;
                b.Loops.Add(new List<Point> { r.BottomLeft, r.BottomRight, r.TopRight, r.TopLeft });
                b.Warnings.Add("No closed board outline found; using the bounding box of the copper.");
            }
        }

        static Rect BoundsOf(List<Point> pts)
        {
            Rect r = Rect.Empty;
            foreach (var p in pts) r.Union(p);
            return r;
        }

        public static double Area(List<Point> p)
        {
            double a = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) a += (p[j].X * p[i].Y - p[i].X * p[j].Y);
            return a / 2;
        }

        static double Dist(Point a, Point b) => (a - b).Length;

        static List<List<Point>> ChainLoops(List<List<Point>> segs, double tol)
        {
            var loops = new List<List<Point>>();
            var used = new bool[segs.Count];
            for (int i = 0; i < segs.Count; i++)
            {
                if (used[i]) continue;
                used[i] = true;
                var chain = new List<Point>(segs[i]);
                bool closed = Dist(chain[0], chain[chain.Count - 1]) < tol && chain.Count > 2;
                int guard = 0;
                while (!closed && guard++ < segs.Count + 5)
                {
                    var end = chain[chain.Count - 1];
                    int found = -1; bool rev = false; double best = tol;
                    for (int j = 0; j < segs.Count; j++)
                    {
                        if (used[j]) continue;
                        var s = segs[j];
                        double d0 = Dist(end, s[0]), d1 = Dist(end, s[s.Count - 1]);
                        if (d0 < best) { best = d0; found = j; rev = false; }
                        if (d1 < best) { best = d1; found = j; rev = true; }
                    }
                    if (found < 0) break;
                    used[found] = true;
                    var add = new List<Point>(segs[found]);
                    if (rev) add.Reverse();
                    chain.AddRange(add.Skip(1));
                    closed = Dist(chain[0], chain[chain.Count - 1]) < tol;
                }
                if (closed)
                {
                    chain.RemoveAt(chain.Count - 1);
                    if (chain.Count >= 3) loops.Add(chain);
                }
            }
            return loops;
        }
    }
}
