using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using GerberViewer.Gerber;

namespace GerberViewer.Render
{
    /// <summary>Builds a WPF 3D model of the board: textured top/bottom faces, edge walls and drill barrels.</summary>
    public static class Board3D
    {
        public static Model3DGroup Build(Board b, RasterSpec spec, BitmapSource topImg, BitmapSource bottomImg,
                                         BoardStyle style, double thickness)
        {
            var g = new Model3DGroup();
            var c = new Point((b.Bounds.Left + b.Bounds.Right) / 2, (b.Bounds.Top + b.Bounds.Bottom) / 2);
            double zt = thickness / 2, zb = -thickness / 2;

            // edge walls
            var edge = new MeshGeometry3D();
            foreach (var loop in b.Loops) Extrude(edge, loop, c, zb, zt);
            var edgeColor = Shade(style.Substrate, 0.85);
            g.Children.Add(Model(edge, new SolidColorBrush(edgeColor)));

            // drill walls
            var plated = new MeshGeometry3D();
            var npth = new MeshGeometry3D();
            foreach (var h in b.AllHoles)
            {
                var outline = HoleOutline(h);
                Extrude(h.Plated ? plated : npth, outline, c, zb, zt);
            }
            if (plated.Positions.Count > 0) g.Children.Add(Model(plated, new SolidColorBrush(Shade(style.FinishColor, 0.9))));
            if (npth.Positions.Count > 0) g.Children.Add(Model(npth, new SolidColorBrush(Shade(style.Substrate, 0.7))));

            // faces (textures carry the board shape and holes in their alpha channel)
            double x0 = spec.MinX - c.X, x1 = spec.MinX + spec.WidthMm - c.X;
            double y1 = spec.MaxY - c.Y, y0 = spec.MaxY - spec.HeightMm - c.Y;
            g.Children.Add(Face(x0, y0, x1, y1, zt, true, Downscale(topImg, 2048)));
            g.Children.Add(Face(x0, y0, x1, y1, zb, false, Downscale(bottomImg, 2048)));
            g.Freeze();
            return g;
        }

        static Color Shade(Color c, double k) => Color.FromRgb((byte)Math.Min(255, c.R * k), (byte)Math.Min(255, c.G * k), (byte)Math.Min(255, c.B * k));

        static GeometryModel3D Model(MeshGeometry3D mesh, Brush brush)
        {
            var m = new DiffuseMaterial(brush);
            return new GeometryModel3D(mesh, m) { BackMaterial = m };
        }

        static List<Point> HoleOutline(Drill h)
        {
            double r = h.Dia / 2;
            int seg = Math.Max(12, Math.Min(32, (int)(r * 24)));
            var pts = new List<Point>();
            if (h.End is Point e && (e - h.P).Length > 1e-6)
            {
                var d = e - h.P; double a = Math.Atan2(d.Y, d.X);
                for (int k = 0; k <= seg / 2; k++)
                {
                    double t = a + Math.PI / 2 + Math.PI * k / (seg / 2);
                    pts.Add(new Point(h.P.X + r * Math.Cos(t), h.P.Y + r * Math.Sin(t)));
                }
                for (int k = 0; k <= seg / 2; k++)
                {
                    double t = a - Math.PI / 2 + Math.PI * k / (seg / 2);
                    pts.Add(new Point(e.X + r * Math.Cos(t), e.Y + r * Math.Sin(t)));
                }
            }
            else
            {
                for (int k = 0; k < seg; k++)
                {
                    double t = 2 * Math.PI * k / seg;
                    pts.Add(new Point(h.P.X + r * Math.Cos(t), h.P.Y + r * Math.Sin(t)));
                }
            }
            return pts;
        }

        static void Extrude(MeshGeometry3D mesh, List<Point> loop, Point c, double zb, double zt)
        {
            int n = loop.Count;
            for (int i = 0; i < n; i++)
            {
                var a = loop[i]; var b = loop[(i + 1) % n];
                int s = mesh.Positions.Count;
                mesh.Positions.Add(new Point3D(a.X - c.X, a.Y - c.Y, zb));
                mesh.Positions.Add(new Point3D(b.X - c.X, b.Y - c.Y, zb));
                mesh.Positions.Add(new Point3D(b.X - c.X, b.Y - c.Y, zt));
                mesh.Positions.Add(new Point3D(a.X - c.X, a.Y - c.Y, zt));
                mesh.TriangleIndices.Add(s); mesh.TriangleIndices.Add(s + 1); mesh.TriangleIndices.Add(s + 2);
                mesh.TriangleIndices.Add(s); mesh.TriangleIndices.Add(s + 2); mesh.TriangleIndices.Add(s + 3);
            }
        }

        static GeometryModel3D Face(double x0, double y0, double x1, double y1, double z, bool top, BitmapSource img)
        {
            var mesh = new MeshGeometry3D();
            mesh.Positions.Add(new Point3D(x0, y0, z));
            mesh.Positions.Add(new Point3D(x1, y0, z));
            mesh.Positions.Add(new Point3D(x1, y1, z));
            mesh.Positions.Add(new Point3D(x0, y1, z));
            mesh.TextureCoordinates.Add(new Point(0, 1));
            mesh.TextureCoordinates.Add(new Point(1, 1));
            mesh.TextureCoordinates.Add(new Point(1, 0));
            mesh.TextureCoordinates.Add(new Point(0, 0));
            var nrm = new Vector3D(0, 0, top ? 1 : -1);
            for (int i = 0; i < 4; i++) mesh.Normals.Add(nrm);
            if (top) { mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(1); mesh.TriangleIndices.Add(2); mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(2); mesh.TriangleIndices.Add(3); }
            else { mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(2); mesh.TriangleIndices.Add(1); mesh.TriangleIndices.Add(0); mesh.TriangleIndices.Add(3); mesh.TriangleIndices.Add(2); }

            var brush = new ImageBrush(img)
            {
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 1),
                Stretch = Stretch.Fill,
                TileMode = TileMode.None,
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.HighQuality);
            var mat = new MaterialGroup();
            mat.Children.Add(new DiffuseMaterial(brush));
            return new GeometryModel3D(mesh, mat); // no back material: invisible from the other side
        }

        static BitmapSource Downscale(BitmapSource src, int max)
        {
            int m = Math.Max(src.PixelWidth, src.PixelHeight);
            if (m <= max) return src;
            double k = (double)max / m;
            var tb = new TransformedBitmap(src, new ScaleTransform(k, k));
            var wb = new WriteableBitmap(tb);
            wb.Freeze();
            return wb;
        }
    }

    /// <summary>Orbit camera around the origin with Z up.</summary>
    public sealed class OrbitCamera
    {
        public double Yaw = -25, Pitch = 55, Distance = 150;
        public Vector3D Pan;
        public readonly PerspectiveCamera Camera = new PerspectiveCamera { FieldOfView = 35, UpDirection = new Vector3D(0, 0, 1) };

        public void Update()
        {
            Pitch = Math.Max(-89.5, Math.Min(89.5, Pitch));
            double y = Yaw * Math.PI / 180, p = Pitch * Math.PI / 180;
            var dir = new Vector3D(Math.Cos(p) * Math.Sin(y), -Math.Cos(p) * Math.Cos(y), Math.Sin(p));
            var target = (Point3D)Pan;
            Camera.Position = target + dir * Distance;
            Camera.LookDirection = -dir;
            Camera.NearPlaneDistance = Distance * 0.01;
            Camera.FarPlaneDistance = Distance * 10;
        }

        /// <summary>Ray through a pixel of a viewport of the given size.</summary>
        void Ray(Point px, Size size, out Point3D origin, out Vector3D dir)
        {
            var look = Camera.LookDirection; look.Normalize();
            var right = Vector3D.CrossProduct(look, Camera.UpDirection); right.Normalize();
            var up = Vector3D.CrossProduct(right, look); up.Normalize();
            double tw = Math.Tan(Camera.FieldOfView * Math.PI / 360); // WPF field of view is horizontal
            double th = tw * size.Height / Math.Max(1, size.Width);
            double nx = 2 * px.X / Math.Max(1, size.Width) - 1, ny = 1 - 2 * px.Y / Math.Max(1, size.Height);
            origin = Camera.Position;
            dir = look + right * (nx * tw) + up * (ny * th);
        }

        /// <summary>The point under the mouse: on the board (z = 0) if the ray hits it, otherwise on a plane facing the camera through the orbit centre.</summary>
        public Point3D? Pick(Point px, Size size)
        {
            Ray(px, size, out var o, out var d);
            if (Math.Abs(d.Z) > 1e-4)
            {
                double t = -o.Z / d.Z;
                if (t > 0 && t < Distance * 20) return o + d * t;
            }
            var n = Camera.LookDirection; n.Normalize();
            double den = Vector3D.DotProduct(d, n);
            if (Math.Abs(den) < 1e-9) return null;
            double tt = Vector3D.DotProduct((Point3D)Pan - o, n) / den;
            return o + d * tt;
        }

        /// <summary>Moves the camera sideways so the grabbed world point sits under the mouse.</summary>
        public void DragTo(Point3D grabbed, Point px, Size size)
        {
            Ray(px, size, out var o, out var d);
            // intersect with the plane through the grabbed point that the grab was made on
            Vector3D n = Math.Abs(grabbed.Z) < 1e-6 ? new Vector3D(0, 0, 1) : Camera.LookDirection;
            n.Normalize();
            double den = Vector3D.DotProduct(d, n);
            if (Math.Abs(den) < 1e-6) return;
            double t = Vector3D.DotProduct(grabbed - o, n) / den;
            if (t <= 0) return;
            var hit = o + d * t;
            Pan += grabbed - hit;
            Update();
        }
    }
}
