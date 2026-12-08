using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using GerberViewer.Gerber;
using GerberViewer.Render;
using GerberViewer.UI;

namespace GerberViewer
{
    public partial class MainWindow : Window
    {
        // Colours offered by JLCPCB and PCBWay. Neither fab publishes exact values, so these are
        // matched by eye to photos of their boards.
        static readonly (string, Color)[] MaskPresets =
        {
            ("Green (JLCPCB / PCBWay)", Color.FromRgb(0x05, 0x86, 0x3C)),
            ("Purple (JLCPCB / PCBWay)", Color.FromRgb(0x5E, 0x1C, 0xB4)),
            ("Red (JLCPCB / PCBWay)", Color.FromRgb(0xD0, 0x12, 0x1E)),
            ("Blue (JLCPCB / PCBWay)", Color.FromRgb(0x06, 0x4C, 0xC8)),
            ("Yellow (JLCPCB / PCBWay)", Color.FromRgb(0xF5, 0xC8, 0x00)),
            ("White (JLCPCB / PCBWay)", Color.FromRgb(0xF6, 0xF6, 0xF3)),
            ("Black (JLCPCB / PCBWay)", Color.FromRgb(0x10, 0x10, 0x12)),
            ("Matte black (PCBWay)", Color.FromRgb(0x2B, 0x2B, 0x2E)),
            ("Matte green (PCBWay)", Color.FromRgb(0x24, 0x6E, 0x44)),
            ("Orange (PCBWay)", Color.FromRgb(0xF0, 0x6A, 0x0F)),
            ("Pink (PCBWay)", Color.FromRgb(0xF2, 0x5C, 0xA8)),
            ("Grey (PCBWay)", Color.FromRgb(0x86, 0x8C, 0x94)),
        };
        static readonly (string, Color)[] SilkPresets =
        {
            ("White", Color.FromRgb(0xFA, 0xFA, 0xF7)),
            ("Black", Color.FromRgb(0x14, 0x14, 0x14)),
            ("Yellow", Color.FromRgb(0xFF, 0xD8, 0x1A)),
        };
        static readonly (string, Color)[] SubPresets =
        {
            ("FR-4 (natural)", Color.FromRgb(0xD2, 0xB8, 0x62)),
            ("Aluminium core", Color.FromRgb(0xB8, 0xBE, 0xC4)),
            ("Flex (polyimide amber)", Color.FromRgb(0xD8, 0x8A, 0x1C)),
            ("Black FR-4", Color.FromRgb(0x1C, 0x1C, 0x1E)),
        };

        readonly BoardStyle _style = new BoardStyle();
        readonly SwatchPicker _mask, _silk, _sub;
        Scene _scene;
        double _thickness = 1.6;
        readonly OrbitCamera _cam = new OrbitCamera();
        readonly ModelVisual3D _boardVisual = new ModelVisual3D();
        bool _settingsLoaded;
        readonly DispatcherTimerLite _recomposeTimer;

        public MainWindow()
        {
            InitializeComponent();
            LoadSettings();

            _mask = new SwatchPicker(MaskPresets, _style.Mask);
            _silk = new SwatchPicker(SilkPresets, _style.Silk);
            _sub = new SwatchPicker(SubPresets, _style.Substrate);
            MaskHost.Content = _mask; SilkHost.Content = _silk; SubHost.Content = _sub;
            _mask.ColorChanged += c => { _style.Mask = c; StyleChanged(); };
            _silk.ColorChanged += c => { _style.Silk = c; StyleChanged(); };
            _sub.ColorChanged += c => { _style.Substrate = c; StyleChanged(); };
            FinishGold.IsChecked = _style.Finish != PadFinish.HaslLead;
            FinishLead.IsChecked = _style.Finish == PadFinish.HaslLead;
            ThickSlider.Value = _thickness;
            ThickBox.Text = _thickness.ToString("0.0#");
            _settingsLoaded = true;

            Viewport.Camera = _cam.Camera;
            Viewport.Children.Add(new ModelVisual3D { Content = Scene.Lights() });
            Viewport.Children.Add(_boardVisual);
            _cam.Update();

            _recomposeTimer = new DispatcherTimerLite(TimeSpan.FromMilliseconds(60), Recompose);

            foreach (var v in new[] { TopView, BottomView, BothTop, BothBottom })
                v.StatusChanged += s => Status.Text = $"Zoom {s}.   Scroll to zoom, drag to pan, double-click to fit.";

            Drop += OnDrop;
        }

        // ------------------------------------------------------------------ loading

        void Open_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Open Gerber files",
                Filter = "Gerber zip (*.zip)|*.zip|Gerber / drill files|*.*",
                Multiselect = true,
            };
            if (dlg.ShowDialog(this) != true) return;
            if (dlg.FileNames.Length == 1) LoadPath(dlg.FileName);
            else LoadFiles(dlg.FileNames);
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (paths.Length == 1) LoadPath(paths[0]); else LoadFiles(paths);
        }

        public void LoadPath(string path) => Load(() => BoardLoader.LoadPath(path));
        void LoadFiles(string[] paths) => Load(() => BoardLoader.LoadFiles(paths));

        async void Load(Func<Board> loader)
        {
            Busy.Visibility = Visibility.Visible;
            BusyText.Text = "Loading board...";
            OpenBtn.IsEnabled = false;
            var style = CloneStyle();
            try
            {
                var scene = await RunSta(() =>
                {
                    var s = Scene.FromBoard(loader(), Exporter.RasterMax);
                    s.Compose(style);
                    return s;
                });
                _scene = scene;
                ShowBoardInfo();
                EmptyHint.Visibility = Visibility.Collapsed;
                SaveBtn.IsEnabled = true;
                ApplyImages(keepView: false);
                Rebuild3D();
                var c = Scene.DefaultCamera(_scene.Board);
                _cam.Distance = c.Distance; _cam.Yaw = c.Yaw; _cam.Pitch = c.Pitch; _cam.Pan = new Vector3D(); _cam.Update();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not load the Gerber files:\n\n" + ex.Message, "Gerber Viewer", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                Busy.Visibility = Visibility.Collapsed;
                OpenBtn.IsEnabled = true;
            }
        }

        static Task<T> RunSta<T>(Func<T> f)
        {
            var tcs = new TaskCompletionSource<T>();
            var t = new Thread(() =>
            {
                try { tcs.SetResult(f()); }
                catch (Exception ex) { tcs.SetException(ex); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            return tcs.Task;
        }

        void ShowBoardInfo()
        {
            var b = _scene.Board;
            BoardName.Text = b.SourceName;
            int holes = b.AllHoles.Count();
            string sides = (b.TopCopper != null ? 1 : 0) + (b.BottomCopper != null ? 1 : 0) == 2 ? "2 layers" : "1 layer";
            BoardInfo.Text = $"{b.Bounds.Width:0.0} x {b.Bounds.Height:0.0} mm  ({b.Bounds.Width / 25.4:0.00} x {b.Bounds.Height / 25.4:0.00} in)\n{sides}, {holes} holes"
                + (b.OutlineFromFile ? "" : "\nNo board outline found, using copper extents");
            LayerList.Text = string.Join("\n", b.Files.OrderBy(f => f.kind).Select(f => $"{Label(f.kind),-12} {f.file}"))
                + (b.Warnings.Count > 0 ? "\n\nWarnings:\n" + string.Join("\n", b.Warnings.Take(20)) : "");
            Title = "Gerber Viewer - " + b.SourceName;
        }

        static string Label(LayerKind k) => k switch
        {
            LayerKind.TopCopper => "Top copper",
            LayerKind.BottomCopper => "Bot copper",
            LayerKind.TopMask => "Top mask",
            LayerKind.BottomMask => "Bot mask",
            LayerKind.TopSilk => "Top silk",
            LayerKind.BottomSilk => "Bot silk",
            LayerKind.TopPaste => "Top paste",
            LayerKind.BottomPaste => "Bot paste",
            LayerKind.Outline => "Outline",
            LayerKind.Drill => "Drill",
            LayerKind.InnerCopper => "Inner (n/a)",
            _ => "(ignored)",
        };

        // ------------------------------------------------------------------ styling

        BoardStyle CloneStyle() => new BoardStyle { Mask = _style.Mask, Silk = _style.Silk, Substrate = _style.Substrate, Finish = _style.Finish };

        void StyleChanged()
        {
            if (!_settingsLoaded) return;
            SaveSettings();
            _recomposeTimer.Kick();
        }

        void Recompose()
        {
            if (_scene == null) return;
            _scene.Compose(_style);
            ApplyImages(keepView: true);
            Rebuild3D();
        }

        void ApplyImages(bool keepView)
        {
            double ppm = _scene.Raster.Spec.Scale;
            TopView.SetImage(_scene.TopImage, ppm, keepView);
            BothTop.SetImage(_scene.TopImage, ppm, keepView);
            BottomView.SetImage(_scene.BottomImageMirrored, ppm, keepView);
            BothBottom.SetImage(_scene.BottomImageMirrored, ppm, keepView);
        }

        void Rebuild3D()
        {
            if (_scene == null) return;
            _boardVisual.Content = _scene.Build3D(_style, _thickness);
        }

        void Finish_Changed(object sender, RoutedEventArgs e)
        {
            if (FinishGold == null || FinishLead == null) return;
            _style.Finish = FinishLead.IsChecked == true ? PadFinish.HaslLead : PadFinish.EnigGold;
            StyleChanged();
        }

        void Thick_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (ThickBox == null) return;
            _thickness = Math.Round(ThickSlider.Value, 2);
            if (!ThickBox.IsKeyboardFocused) ThickBox.Text = _thickness.ToString("0.0#");
            if (!_settingsLoaded) return;
            SaveSettings();
            Rebuild3D();
        }

        void ThickBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) CommitThickness();
        }

        void ThickBox_LostFocus(object sender, RoutedEventArgs e) => CommitThickness();

        void CommitThickness()
        {
            if (double.TryParse(ThickBox.Text.Replace(',', '.').Replace("mm", "").Trim(),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0.05 && v < 20)
            {
                _thickness = v;
                ThickSlider.ValueChanged -= Thick_Changed;
                ThickSlider.Value = Math.Max(ThickSlider.Minimum, Math.Min(ThickSlider.Maximum, v));
                ThickSlider.ValueChanged += Thick_Changed;
                ThickBox.Text = v.ToString("0.0##");
                SaveSettings();
                Rebuild3D();
            }
            else ThickBox.Text = _thickness.ToString("0.0#");
        }

        void ResetColors_Click(object sender, RoutedEventArgs e)
        {
            var d = new BoardStyle();
            _style.Mask = d.Mask; _style.Silk = d.Silk; _style.Substrate = d.Substrate;
            _mask.Select(d.Mask, false); _silk.Select(d.Silk, false); _sub.Select(d.Substrate, false);
            FinishGold.IsChecked = true;
            StyleChanged();
        }

        // ------------------------------------------------------------------ views

        void View_Changed(object sender, RoutedEventArgs e)
        {
            if (TopView == null) return;
            TopView.Visibility = ViewTop.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            BottomView.Visibility = ViewBottom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            BothView.Visibility = ViewBoth.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            ThreeDView.Visibility = View3D.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            Status.Text = View3D.IsChecked == true
                ? "Left-drag to rotate, right-drag to pan, scroll to zoom."
                : "Scroll to zoom, drag to pan, double-click to fit.";
        }

        Point _vpLast; MouseButton? _vpButton; Point3D? _grab;

        void Vp_Down(object sender, MouseButtonEventArgs e)
        {
            _vpLast = e.GetPosition(ThreeDView);
            _vpButton = e.ChangedButton;
            if (_vpButton == MouseButton.Right)
                _grab = _cam.Pick(_vpLast, new Size(ThreeDView.ActualWidth, ThreeDView.ActualHeight));
            ThreeDView.CaptureMouse();
        }

        void Vp_Move(object sender, MouseEventArgs e)
        {
            if (_vpButton == null) return;
            var p = e.GetPosition(ThreeDView);
            var d = p - _vpLast; _vpLast = p;
            if (_vpButton == MouseButton.Left)
            {
                _cam.Yaw -= d.X * 0.4;
                _cam.Pitch += d.Y * 0.4;
                _cam.Update();
            }
            else if (_grab is Point3D g)
                _cam.DragTo(g, p, new Size(ThreeDView.ActualWidth, ThreeDView.ActualHeight));
        }

        void Vp_Up(object sender, MouseButtonEventArgs e)
        {
            _vpButton = null; _grab = null;
            ThreeDView.ReleaseMouseCapture();
        }

        void Vp_Wheel(object sender, MouseWheelEventArgs e)
        {
            _cam.Distance *= e.Delta > 0 ? 1 / 1.15 : 1.15;
            _cam.Distance = Math.Max(5, Math.Min(5000, _cam.Distance));
            _cam.Update();
        }

        void Cam_Top(object s, RoutedEventArgs e) { _cam.Yaw = 0; _cam.Pitch = 89.5; _cam.Pan = new Vector3D(); _cam.Update(); }
        void Cam_Bottom(object s, RoutedEventArgs e) { _cam.Yaw = 180; _cam.Pitch = -89.5; _cam.Pan = new Vector3D(); _cam.Update(); }
        void Cam_Edge(object s, RoutedEventArgs e) { _cam.Yaw = 15; _cam.Pitch = 6; _cam.Update(); }
        void Cam_Reset(object s, RoutedEventArgs e)
        {
            if (_scene == null) return;
            var c = Scene.DefaultCamera(_scene.Board);
            _cam.Distance = c.Distance; _cam.Yaw = c.Yaw; _cam.Pitch = c.Pitch; _cam.Pan = new Vector3D(); _cam.Update();
        }

        // ------------------------------------------------------------------ saving

        void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_scene == null) return;
            string which = View3D.IsChecked == true ? "3d" : ViewBottom.IsChecked == true ? "bottom" : "top";
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "PNG image (*.png)|*.png",
                FileName = Path.GetFileNameWithoutExtension(_scene.Board.SourceName) + "_" + which + ".png",
            };
            if (dlg.ShowDialog(this) != true) return;
            if (which == "3d")
            {
                int w = Math.Max(800, (int)ThreeDView.ActualWidth * 2), h = Math.Max(600, (int)ThreeDView.ActualHeight * 2);
                var snapCam = new OrbitCamera { Yaw = _cam.Yaw, Pitch = _cam.Pitch, Distance = _cam.Distance, Pan = _cam.Pan };
                snapCam.Update();
                var bmp = Exporter.Snapshot3D(_scene.Build3D(_style, _thickness), snapCam, w, h, Color.FromRgb(0x2A, 0x2A, 0x30));
                Exporter.SavePng(bmp, dlg.FileName);
            }
            else
            {
                Exporter.SavePng(which == "bottom" ? _scene.BottomImageMirrored : _scene.TopImage, dlg.FileName);
            }
            Status.Text = "Saved " + dlg.FileName;
        }

        // ------------------------------------------------------------------ settings

        static string SettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GerberViewer", "settings.json");

        sealed class Settings
        {
            public string Mask { get; set; }
            public string Silk { get; set; }
            public string Substrate { get; set; }
            public string Finish { get; set; }
            public double Thickness { get; set; }
        }

        void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath));
                if (s == null) return;
                if (s.Mask != null) _style.Mask = (Color)ColorConverter.ConvertFromString(s.Mask);
                if (s.Silk != null) _style.Silk = (Color)ColorConverter.ConvertFromString(s.Silk);
                if (s.Substrate != null) _style.Substrate = (Color)ColorConverter.ConvertFromString(s.Substrate);
                // settings saved with the first version's default colours move to the new defaults
                var d = new BoardStyle();
                if (s.Mask == "#4A1F8C") _style.Mask = d.Mask;
                if (s.Silk == "#F4F4F0") _style.Silk = d.Silk;
                if (s.Substrate == "#C8B87E") _style.Substrate = d.Substrate;
                _style.Finish = s.Finish == "HASL" ? PadFinish.HaslLead : PadFinish.EnigGold;
                if (s.Thickness > 0.05 && s.Thickness < 20) _thickness = s.Thickness;
            }
            catch { /* ignore broken settings */ }
        }

        void SaveSettings()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
                string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                var s = new Settings
                {
                    Mask = Hex(_style.Mask), Silk = Hex(_style.Silk), Substrate = Hex(_style.Substrate),
                    Finish = _style.Finish == PadFinish.HaslLead ? "HASL" : "ENIG", Thickness = _thickness,
                };
                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(s));
            }
            catch { }
        }
    }

    /// <summary>Coalesces rapid changes (e.g. clicking through colours) into one update.</summary>
    sealed class DispatcherTimerLite
    {
        readonly System.Windows.Threading.DispatcherTimer _t;
        public DispatcherTimerLite(TimeSpan delay, Action a)
        {
            _t = new System.Windows.Threading.DispatcherTimer { Interval = delay };
            _t.Tick += (s, e) => { _t.Stop(); a(); };
        }
        public void Kick() { _t.Stop(); _t.Start(); }
    }
}
