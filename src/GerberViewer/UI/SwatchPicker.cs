using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace GerberViewer.UI
{
    /// <summary>A row of colour swatches plus a "Custom..." button that opens the Windows colour dialog.</summary>
    public sealed class SwatchPicker : WrapPanel
    {
        readonly List<(Color color, Border border)> _swatches = new List<(Color, Border)>();
        readonly Border _custom;
        readonly Brush _customFill;
        Color _selected;

        public event Action<Color> ColorChanged;

        public SwatchPicker(IEnumerable<(string name, Color color)> presets, Color initial)
        {
            Margin = new Thickness(0, 2, 0, 8);
            foreach (var (name, color) in presets)
            {
                var b = MakeSwatch(new SolidColorBrush(color), name);
                var c = color;
                b.MouseLeftButtonUp += (s, e) => Select(c, true);
                _swatches.Add((color, b));
                Children.Add(b);
            }
            _customFill = HueWheel();
            _custom = MakeSwatch(_customFill, "Custom colour...");
            _custom.MouseLeftButtonUp += (s, e) => PickCustom();
            Children.Add(_custom);
            Select(initial, false);
        }

        public Color SelectedColor => _selected;

        /// <summary>A round colour-wheel brush: hue around the circle, fading to white in the middle.</summary>
        static Brush HueWheel()
        {
            var g = new DrawingGroup();
            const int n = 36;
            for (int i = 0; i < n; i++)
            {
                double a0 = 2 * Math.PI * i / n, a1 = 2 * Math.PI * (i + 1.05) / n;
                var fig = new PathFigure { StartPoint = new Point(50, 50), IsClosed = true };
                fig.Segments.Add(new LineSegment(new Point(50 + 50 * Math.Cos(a0), 50 + 50 * Math.Sin(a0)), false));
                fig.Segments.Add(new ArcSegment(new Point(50 + 50 * Math.Cos(a1), 50 + 50 * Math.Sin(a1)), new Size(50, 50), 0, false, SweepDirection.Clockwise, false));
                g.Children.Add(new GeometryDrawing(new SolidColorBrush(FromHue(360.0 * i / n)), null, new PathGeometry(new[] { fig })));
            }
            var centre = new RadialGradientBrush(Color.FromArgb(0xE0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255));
            g.Children.Add(new GeometryDrawing(centre, null, new EllipseGeometry(new Point(50, 50), 50, 50)));
            var b = new DrawingBrush(g) { Stretch = Stretch.Fill };
            b.Freeze();
            return b;
        }

        static Color FromHue(double h)
        {
            double x = 1 - Math.Abs(h / 60 % 2 - 1);
            double r = 0, gr = 0, bl = 0;
            if (h < 60) { r = 1; gr = x; } else if (h < 120) { r = x; gr = 1; } else if (h < 180) { gr = 1; bl = x; }
            else if (h < 240) { gr = x; bl = 1; } else if (h < 300) { r = x; bl = 1; } else { r = 1; bl = x; }
            return Color.FromRgb((byte)(r * 255), (byte)(gr * 255), (byte)(bl * 255));
        }

        static Border MakeSwatch(Brush fill, string tip)
        {
            return new Border
            {
                Width = 26, Height = 26,
                Margin = new Thickness(0, 0, 5, 5),
                CornerRadius = new CornerRadius(13),
                Background = fill,
                BorderThickness = new Thickness(2),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5c)),
                ToolTip = tip,
                Cursor = Cursors.Hand,
                ClipToBounds = true,
            };
        }

        public void Select(Color c, bool raise)
        {
            _selected = c;
            bool matched = false;
            foreach (var (color, border) in _swatches)
            {
                bool on = color == c;
                matched |= on;
                border.BorderBrush = on ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5c));
                border.BorderThickness = new Thickness(on ? 3 : 2);
            }
            if (matched)
            {
                _custom.Background = _customFill;
                _custom.BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x5c));
                _custom.BorderThickness = new Thickness(2);
                _custom.ToolTip = "Custom colour...";
            }
            else
            {
                _custom.Background = new SolidColorBrush(c);
                _custom.BorderBrush = Brushes.White;
                _custom.BorderThickness = new Thickness(3);
                _custom.ToolTip = $"Custom #{c.R:X2}{c.G:X2}{c.B:X2} (click to change)";
            }
            if (raise) ColorChanged?.Invoke(c);
        }

        void PickCustom()
        {
            using (var dlg = new System.Windows.Forms.ColorDialog
            {
                FullOpen = true,
                AnyColor = true,
                Color = System.Drawing.Color.FromArgb(_selected.R, _selected.G, _selected.B),
            })
            {
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    Select(Color.FromRgb(dlg.Color.R, dlg.Color.G, dlg.Color.B), true);
            }
        }
    }
}
