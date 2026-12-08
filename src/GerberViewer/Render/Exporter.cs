using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using GerberViewer.Gerber;

namespace GerberViewer.Render
{
    public static class Exporter
    {
        public const int RasterMax = 3600;

        public static void SavePng(BitmapSource bmp, string path)
        {
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) enc.Save(fs);
        }

        /// <summary>Puts a bitmap on a solid background (for PNG exports that should not be see-through).</summary>
        public static BitmapSource OnBackground(BitmapSource img, Color bg, int margin)
        {
            int w = img.PixelWidth + margin * 2, h = img.PixelHeight + margin * 2;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(bg), null, new Rect(0, 0, w, h));
                dc.DrawImage(img, new Rect(margin, margin, img.PixelWidth, img.PixelHeight));
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>Renders a 3D model to a bitmap without a window.</summary>
        public static BitmapSource Snapshot3D(Model3DGroup model, OrbitCamera cam, int w, int h, Color bg)
        {
            var vp = new Viewport3D { Width = w, Height = h, Camera = cam.Camera };
            vp.Children.Add(new ModelVisual3D { Content = Scene.Lights() });
            vp.Children.Add(new ModelVisual3D { Content = model });
            var border = new Border { Width = w, Height = h, Background = new SolidColorBrush(bg), Child = vp };
            border.Measure(new Size(w, h));
            border.Arrange(new Rect(0, 0, w, h));
            border.UpdateLayout();
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(border);
            rtb.Freeze();
            return rtb;
        }

        public static void RenderAll(string input, string outDir, BoardStyle style, double thickness, TextWriter log)
        {
            Directory.CreateDirectory(outDir);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var scene = Scene.Load(input, RasterMax);
            var report = new System.Text.StringBuilder();
            report.AppendLine($"Loaded in {sw.ElapsedMilliseconds} ms");
            report.AppendLine($"Board: {scene.Board.Bounds.Width:0.00} x {scene.Board.Bounds.Height:0.00} mm, outline from file: {scene.Board.OutlineFromFile}, loops: {scene.Board.Loops.Count}");
            report.AppendLine($"Raster: {scene.Raster.Spec.Width} x {scene.Raster.Spec.Height} px ({scene.Raster.Spec.Scale:0.0} px/mm)");
            foreach (var (f, k) in scene.Board.Files) report.AppendLine($"  {k,-13} {f}");
            int holes = 0; foreach (var _ in scene.Board.AllHoles) holes++;
            report.AppendLine($"Holes: {holes}");
            foreach (var w in scene.Board.Warnings) report.AppendLine("WARN " + w);

            sw.Restart();
            scene.Compose(style);
            report.AppendLine($"Composed in {sw.ElapsedMilliseconds} ms");
            var bg = Color.FromRgb(0x2A, 0x2A, 0x30);
            SavePng(OnBackground(scene.TopImage, bg, 40), Path.Combine(outDir, "top.png"));
            SavePng(OnBackground(scene.BottomImageMirrored, bg, 40), Path.Combine(outDir, "bottom.png"));

            var model = scene.Build3D(style, thickness);
            var cam = Scene.DefaultCamera(scene.Board);
            SavePng(Snapshot3D(model, cam, 1600, 1100, bg), Path.Combine(outDir, "3d.png"));
            cam.Pitch = -50; cam.Yaw = 150; cam.Update();
            SavePng(Snapshot3D(model, cam, 1600, 1100, bg), Path.Combine(outDir, "3d_bottom.png"));
            cam.Pitch = 8; cam.Yaw = 10; cam.Distance *= 0.45; cam.Update();
            SavePng(Snapshot3D(model, cam, 1600, 1100, bg), Path.Combine(outDir, "3d_edge.png"));
            File.WriteAllText(Path.Combine(outDir, "report.txt"), report.ToString());
        }
    }

    /// <summary>A loaded board with its raster masks and composited images.</summary>
    public sealed class Scene
    {
        public Board Board;
        public BoardRaster Raster;
        public BitmapSource TopImage, BottomImage, BottomImageMirrored;

        public static Scene Load(string path, int rasterMax)
        {
            var b = BoardLoader.LoadPath(path);
            return FromBoard(b, rasterMax);
        }

        public static Scene FromBoard(Board b, int rasterMax)
        {
            return new Scene { Board = b, Raster = BoardRaster.Build(b, rasterMax) };
        }

        public void Compose(BoardStyle style)
        {
            TopImage = Compositor.Compose(Raster, style, true);
            BottomImage = Compositor.Compose(Raster, style, false);
            BottomImageMirrored = Compositor.Mirror(BottomImage);
        }

        public Model3DGroup Build3D(BoardStyle style, double thickness)
            => Board3D.Build(Board, Raster.Spec, TopImage, BottomImage, style, thickness);

        public static Model3DGroup Lights()
        {
            var g = new Model3DGroup();
            g.Children.Add(new AmbientLight(Color.FromRgb(0x70, 0x70, 0x70)));
            g.Children.Add(new DirectionalLight(Color.FromRgb(0xA0, 0xA0, 0xA0), new Vector3D(-0.35, 0.45, -1)));
            g.Children.Add(new DirectionalLight(Color.FromRgb(0x80, 0x80, 0x80), new Vector3D(0.35, -0.45, 1)));
            g.Children.Add(new DirectionalLight(Color.FromRgb(0x30, 0x30, 0x30), new Vector3D(1, 0.2, 0)));
            g.Freeze();
            return g;
        }

        public static OrbitCamera DefaultCamera(Board b)
        {
            var cam = new OrbitCamera { Distance = Math.Max(b.Bounds.Width * 1.9, b.Bounds.Height * 2.9) + 10 };
            cam.Update();
            return cam;
        }
    }
}
