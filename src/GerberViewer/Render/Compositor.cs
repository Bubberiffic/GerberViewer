using System;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GerberViewer.Gerber;

namespace GerberViewer.Render
{
    public enum PadFinish { EnigGold, HaslLead }

    public sealed class BoardStyle
    {
        public Color Mask = Color.FromRgb(0x5E, 0x1C, 0xB4);
        public Color Silk = Color.FromRgb(0xFA, 0xFA, 0xF7);
        public Color Substrate = Color.FromRgb(0xD2, 0xB8, 0x62);
        public PadFinish Finish = PadFinish.EnigGold;

        public Color FinishColor => Finish == PadFinish.EnigGold
            ? Color.FromRgb(0xEE, 0xB4, 0x2C)
            : Color.FromRgb(0xCF, 0xD3, 0xD8);
    }

    /// <summary>Rasterised coverage masks for one board.</summary>
    public sealed class BoardRaster
    {
        public RasterSpec Spec;
        public byte[] Board, Drills, PlatedDrills;
        public byte[] TopCopper, TopMask, TopSilk;
        public byte[] BottomCopper, BottomMask, BottomSilk;

        public static BoardRaster Build(Board b, int maxPixels)
        {
            var spec = RasterSpec.For(b.Bounds, maxPixels);
            return new BoardRaster
            {
                Spec = spec,
                Board = Rasterizer.BoardMask(b, spec),
                Drills = Rasterizer.Drills(b, spec),
                PlatedDrills = Rasterizer.Drills(b, spec, platedOnly: true),
                TopCopper = Rasterizer.Layer(b.TopCopper, spec),
                TopMask = Rasterizer.Layer(b.TopMask, spec),
                TopSilk = Rasterizer.Layer(b.TopSilk, spec),
                BottomCopper = Rasterizer.Layer(b.BottomCopper, spec),
                BottomMask = Rasterizer.Layer(b.BottomMask, spec),
                BottomSilk = Rasterizer.Layer(b.BottomSilk, spec),
            };
        }
    }

    /// <summary>Combines the coverage masks into a coloured, see-through image of one side.</summary>
    public static class Compositor
    {
        struct C3 { public float R, G, B; public C3(float r, float g, float b) { R = r; G = g; B = b; } }

        static C3 F(Color c) => new C3(c.R / 255f, c.G / 255f, c.B / 255f);
        static C3 Lerp(C3 a, C3 b, float t) => new C3(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);
        static C3 Mul(C3 a, float k) => new C3(a.R * k, a.G * k, a.B * k);
        static float Cl(float v) => v < 0 ? 0 : v > 1 ? 1 : v;
        static C3 Brighten(C3 a, float k) => new C3(Cl(a.R * k), Cl(a.G * k), Cl(a.B * k));
        static C3 Sat(C3 a, float k)
        {
            float l = 0.299f * a.R + 0.587f * a.G + 0.114f * a.B;
            return new C3(Cl(l + (a.R - l) * k), Cl(l + (a.G - l) * k), Cl(l + (a.B - l) * k));
        }
        static C3 Lift(C3 a, float k) => new C3(a.R + (1 - a.R) * k, a.G + (1 - a.G) * k, a.B + (1 - a.B) * k);

        /// <param name="top">true for the top side.</param>
        /// <returns>Image as seen through the board from above (not mirrored).</returns>
        public static BitmapSource Compose(BoardRaster r, BoardStyle st, bool top)
        {
            int w = r.Spec.Width, h = r.Spec.Height, n = w * h;
            byte[] cu = top ? r.TopCopper : r.BottomCopper;
            byte[] mask = top ? r.TopMask : r.BottomMask;
            byte[] silk = top ? r.TopSilk : r.BottomSilk;
            byte[] board = r.Board, drill = r.Drills, pdrill = r.PlatedDrills;

            C3 sub = F(st.Substrate);
            C3 maskC = F(st.Mask);
            C3 copperRaw = new C3(0.78f, 0.47f, 0.24f);
            C3 maskOverSub = Sat(Lerp(sub, maskC, 0.93f), 1.08f);
            // copper under the mask shows up as a brighter version of the same hue
            C3 maskOverCu = Sat(Lift(Brighten(Lerp(Lerp(sub, maskC, 0.90f), copperRaw, 0.06f), 1.16f), 0.05f), 1.08f);
            C3 fin = F(st.FinishColor);
            C3 finEdge = Mul(fin, 0.80f);
            C3 bare = Mul(sub, 0.93f);
            C3 silkC = F(st.Silk);

            var px = new byte[n * 4];
            Parallel.For(0, h, y =>
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x;
                    float b = board[i] / 255f;
                    if (drill != null) b *= 1f - drill[i] / 255f;
                    if (b <= 0.002f) continue;

                    float c = cu != null ? cu[i] / 255f : 0f;
                    float o = mask != null ? mask[i] / 255f : 1f; // no mask layer: everything exposed
                    float s = silk != null ? silk[i] / 255f : 0f;

                    // plated barrels: show finish just around the hole
                    if (pdrill != null && c < 1f)
                    {
                        float ring = RingAround(pdrill, w, h, x, y);
                        if (ring > c) { c = ring; o = Math.Max(o, ring); }
                    }

                    // shade exposed copper slightly darker near its edges for a bit of depth
                    float edge = c < 1f ? 1f : EdgeFactor(cu, w, h, x, y);
                    C3 finish = Lerp(finEdge, fin, edge);

                    C3 masked = Lerp(maskOverSub, maskOverCu, c);
                    C3 open = Lerp(bare, finish, c);
                    C3 col = Lerp(masked, open, o);
                    float se = s * (1f - o) * 0.97f;
                    col = Lerp(col, silkC, se);

                    int j = i * 4;
                    px[j + 0] = To8(col.B * b);
                    px[j + 1] = To8(col.G * b);
                    px[j + 2] = To8(col.R * b);
                    px[j + 3] = To8(b);
                }
            });
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
            bmp.Freeze();
            return bmp;
        }

        static byte To8(float v) => (byte)(v <= 0 ? 0 : v >= 1 ? 255 : (int)(v * 255f + 0.5f));

        static float EdgeFactor(byte[] cu, int w, int h, int x, int y)
        {
            const int d = 2;
            int x0 = Math.Max(0, x - d), x1 = Math.Min(w - 1, x + d), y0 = Math.Max(0, y - d), y1 = Math.Min(h - 1, y + d);
            int min = 255;
            min = Math.Min(min, cu[y0 * w + x]);
            min = Math.Min(min, cu[y1 * w + x]);
            min = Math.Min(min, cu[y * w + x0]);
            min = Math.Min(min, cu[y * w + x1]);
            return 0.35f + 0.65f * (min / 255f);
        }

        static float RingAround(byte[] pd, int w, int h, int x, int y)
        {
            // a pixel within ~2px of a plated hole edge
            const int d = 2;
            int x0 = Math.Max(0, x - d), x1 = Math.Min(w - 1, x + d), y0 = Math.Max(0, y - d), y1 = Math.Min(h - 1, y + d);
            int m = Math.Max(Math.Max(pd[y0 * w + x], pd[y1 * w + x]), Math.Max(pd[y * w + x0], pd[y * w + x1]));
            return m / 255f;
        }

        public static BitmapSource Mirror(BitmapSource src)
        {
            var tb = new TransformedBitmap(src, new ScaleTransform(-1, 1));
            var wb = new WriteableBitmap(tb);
            wb.Freeze();
            return wb;
        }
    }
}
