using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GerberViewer.UI
{
    /// <summary>Shows an image that can be zoomed with the mouse wheel and panned by dragging. Double-click fits it.</summary>
    public sealed class ZoomPanImage : Border
    {
        readonly Canvas _canvas = new Canvas();
        readonly Image _img = new Image { Stretch = Stretch.None };
        readonly ScaleTransform _scale = new ScaleTransform();
        readonly TranslateTransform _trans = new TranslateTransform();
        Point _dragStart; Point _transStart; bool _dragging;
        bool _userMoved;
        double _pxPerMm = 1;

        public ZoomPanImage()
        {
            ClipToBounds = true;
            Background = Brushes.Transparent;
            var tg = new TransformGroup();
            tg.Children.Add(_scale);
            tg.Children.Add(_trans);
            _img.RenderTransform = tg;
            RenderOptions.SetBitmapScalingMode(_img, BitmapScalingMode.HighQuality);
            _canvas.Children.Add(_img);
            Child = _canvas;
            SizeChanged += (s, e) => { if (!_userMoved) Fit(); };
        }

        public event Action<string> StatusChanged;

        public void SetImage(BitmapSource bmp, double pxPerMm, bool keepView)
        {
            bool first = _img.Source == null;
            _img.Source = bmp;
            _pxPerMm = pxPerMm;
            if (bmp != null)
            {
                _img.Width = bmp.PixelWidth;
                _img.Height = bmp.PixelHeight;
            }
            if (first || !keepView) { _userMoved = false; Fit(); }
        }

        public void Fit()
        {
            if (_img.Source is not BitmapSource b || ActualWidth <= 0 || ActualHeight <= 0) return;
            double k = Math.Min((ActualWidth - 24) / b.PixelWidth, (ActualHeight - 24) / b.PixelHeight);
            if (k <= 0) return;
            _scale.ScaleX = _scale.ScaleY = k;
            _trans.X = (ActualWidth - b.PixelWidth * k) / 2;
            _trans.Y = (ActualHeight - b.PixelHeight * k) / 2;
            Report();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            var p = e.GetPosition(this);
            double f = e.Delta > 0 ? 1.2 : 1 / 1.2;
            double ns = Math.Max(0.02, Math.Min(40, _scale.ScaleX * f));
            f = ns / _scale.ScaleX;
            _trans.X = p.X - (p.X - _trans.X) * f;
            _trans.Y = p.Y - (p.Y - _trans.Y) * f;
            _scale.ScaleX = _scale.ScaleY = ns;
            _userMoved = true;
            Report();
            e.Handled = true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) { _userMoved = false; Fit(); return; }
            _dragging = true;
            _dragStart = e.GetPosition(this);
            _transStart = new Point(_trans.X, _trans.Y);
            CaptureMouse();
            Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_dragging) return;
            var p = e.GetPosition(this);
            _trans.X = _transStart.X + (p.X - _dragStart.X);
            _trans.Y = _transStart.Y + (p.Y - _dragStart.Y);
            _userMoved = true;
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            _dragging = false;
            ReleaseMouseCapture();
            Cursor = null;
        }

        void Report()
        {
            // zoom expressed as screen pixels per mm
            StatusChanged?.Invoke($"{_scale.ScaleX * _pxPerMm:0.#} px/mm");
        }
    }
}
