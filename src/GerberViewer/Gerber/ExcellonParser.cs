using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;

namespace GerberViewer.Gerber
{
    /// <summary>Excellon NC drill parser (holes, G85 slots and simple M15/M16 routing).</summary>
    public static class ExcellonParser
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Regex ToolDef = new Regex(@"^T(\d+)(?:[A-Z][0-9.+-]+)*?C([0-9.]+)", RegexOptions.Compiled);
        static readonly Regex CoordRx = new Regex(@"([XY])([+-]?[0-9.]+)", RegexOptions.Compiled);

        public static bool LooksLikeExcellon(string text)
        {
            int lim = Math.Min(text.Length, 4000);
            string head = text.Substring(0, lim);
            return head.Contains("M48") || Regex.IsMatch(head, @"^T\d+C[0-9.]+", RegexOptions.Multiline) && !head.Contains("%FS");
        }

        public static DrillFile Parse(string text, string name)
        {
            var df = new DrillFile { Name = name };
            string lname = name.ToLowerInvariant();
            if (lname.Contains("npth") || lname.Contains("non-plated") || lname.Contains("nonplated") || lname.Contains("non_plated")
                || text.IndexOf("TYPE=NON_PLATED", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("NonPlated", StringComparison.OrdinalIgnoreCase) >= 0)
                df.Plated = false;

            bool metric = false;
            bool unitsKnown = false;
            bool leadingZerosKept = true; // "LZ": leading zeros present, trailing omitted
            int intDigits = -1, decDigits = -1;
            bool incremental = false;
            var tools = new Dictionary<int, double>();
            int tool = -1;
            double x = 0, y = 0;
            bool routing = false, toolDown = false;
            int interp = 0; // 0 = drill, 1 = route linear

            foreach (var rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith(";"))
                {
                    var ff = Regex.Match(line, @"FILE_FORMAT\s*=\s*(\d+):(\d+)");
                    if (ff.Success) { intDigits = int.Parse(ff.Groups[1].Value); decDigits = int.Parse(ff.Groups[2].Value); }
                    continue;
                }
                int sc = line.IndexOf(';');
                if (sc >= 0) line = line.Substring(0, sc).Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("METRIC") || line.StartsWith("INCH") || line == "M71" || line == "M72")
                {
                    metric = line.StartsWith("METRIC") || line == "M71";
                    unitsKnown = true;
                    if (line.Contains("TZ")) leadingZerosKept = false;
                    if (line.Contains("LZ")) leadingZerosKept = true;
                    var fm = Regex.Match(line, @"(0+)\.(0+)");
                    if (fm.Success) { intDigits = fm.Groups[1].Value.Length; decDigits = fm.Groups[2].Value.Length; }
                    continue;
                }
                if (line == "G90") { incremental = false; continue; }
                if (line == "G91") { incremental = true; continue; }
                if (line.StartsWith("M30") || line.StartsWith("M00")) break;

                var td = ToolDef.Match(line);
                if (td.Success)
                {
                    int t = int.Parse(td.Groups[1].Value, Inv);
                    tools[t] = double.Parse(td.Groups[2].Value, NumberStyles.Float, Inv);
                    tool = t;
                    continue;
                }
                var ts = Regex.Match(line, @"^T(\d+)$");
                if (ts.Success) { tool = int.Parse(ts.Groups[1].Value, Inv); continue; }

                if (line.StartsWith("M15")) { toolDown = true; continue; }
                if (line.StartsWith("M16") || line.StartsWith("M17")) { toolDown = false; continue; }
                if (line.StartsWith("G00")) { routing = true; interp = 0; }
                else if (line.StartsWith("G01") || line.StartsWith("G02") || line.StartsWith("G03")) { interp = 1; }
                else if (line.StartsWith("G05")) { routing = false; toolDown = false; interp = 0; }

                if (!unitsKnown && (intDigits < 0)) { }
                int iD = intDigits > 0 ? intDigits : (metric ? 3 : 2);
                int dD = decDigits > 0 ? decDigits : (metric ? 3 : 4);
                double scale = metric ? 1.0 : 25.4;

                int g85 = line.IndexOf("G85", StringComparison.Ordinal);
                string first = g85 >= 0 ? line.Substring(0, g85) : line;
                string second = g85 >= 0 ? line.Substring(g85 + 3) : null;

                bool hasXY = CoordRx.IsMatch(first);
                if (!hasXY) continue;

                double px = x, py = y;
                ReadXY(first, ref x, ref y, iD, dD, leadingZerosKept, scale, incremental);
                double dia = tools.TryGetValue(tool, out var dd) ? dd * scale : 0.5;

                if (second != null)
                {
                    double x2 = x, y2 = y;
                    ReadXY(second, ref x2, ref y2, iD, dD, leadingZerosKept, scale, incremental);
                    df.Holes.Add(new Drill { P = new Point(x, y), End = new Point(x2, y2), Dia = dia, Plated = df.Plated });
                    x = x2; y = y2;
                }
                else if (routing)
                {
                    if (toolDown && interp == 1)
                        df.Holes.Add(new Drill { P = new Point(px, py), End = new Point(x, y), Dia = dia, Plated = df.Plated });
                }
                else
                {
                    df.Holes.Add(new Drill { P = new Point(x, y), Dia = dia, Plated = df.Plated });
                }
            }
            return df;
        }

        static void ReadXY(string s, ref double x, ref double y, int iD, int dD, bool lz, double scale, bool inc)
        {
            foreach (Match m in CoordRx.Matches(s))
            {
                double v = Num(m.Groups[2].Value, iD, dD, lz) * scale;
                if (m.Groups[1].Value == "X") x = inc ? x + v : v; else y = inc ? y + v : v;
            }
        }

        static double Num(string s, int iD, int dD, bool leadingZerosKept)
        {
            if (s.IndexOf('.') >= 0) return double.Parse(s, NumberStyles.Float, Inv);
            bool neg = s.StartsWith("-");
            string d = s.TrimStart('+', '-');
            double v;
            if (leadingZerosKept)
            {
                if (d.Length < iD + dD) d = d.PadRight(iD + dD, '0');
                v = long.Parse(d, Inv) / Math.Pow(10, d.Length - iD);
            }
            else v = long.Parse(d, Inv) / Math.Pow(10, dD);
            return neg ? -v : v;
        }
    }
}
