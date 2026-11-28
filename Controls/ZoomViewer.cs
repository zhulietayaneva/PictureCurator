using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PictureCurator.Core;

namespace PictureCurator.Controls
{
    /// <summary>
    /// Photo viewer with fit / 100% / free zoom and panning.
    /// All geometry is kept in device pixels so that "100%" means one image pixel per screen pixel.
    /// In fit mode a pre-scaled (WIC Fant) bitmap is drawn 1:1, which avoids GPU resampling and
    /// uploading the full 26 MP texture until the user actually zooms in.
    /// </summary>
    public sealed class ZoomViewer : FrameworkElement
    {
        const double MaxZoom = 16.0;
        const double AnimMs = 140;

        DecodedImage _img;
        ImageSource _placeholder;
        string _message;
        int _w, _h;

        double _zoom = 1, _ox, _oy;     // device px per image px; image origin in device px
        bool _isFit = true;
        double _dpi = 1.0;

        // animation
        readonly Stopwatch _animClock = new Stopwatch();
        double _z0, _x0, _y0, _z1, _x1, _y1;
        bool _animating;

        // mouse
        Point _downPos;
        double _downOx, _downOy;
        bool _dragging, _mouseDown;
        int _downClicks;

        public event Action ViewChanged;      // zoom level or fit state changed
        public event Action FitBoxChanged;    // viewport size changed

        public ZoomViewer()
        {
            Focusable = false;
            ClipToBounds = true;
            SnapsToDevicePixels = true;
        }

        public bool HasImage => _img != null;
        public bool IsFit => _isFit;
        public double Zoom => _zoom;
        public DecodedImage Image => _img;

        double ViewW => Math.Max(1, ActualWidth * _dpi);
        double ViewH => Math.Max(1, ActualHeight * _dpi);

        public FitBox CurrentFitBox => ActualWidth > 0 ? new FitBox(Math.Floor(ViewW), Math.Floor(ViewH)) : null;

        double FitZoom => _w == 0 ? 1 : Math.Min(1.0, Math.Min(ViewW / _w, ViewH / _h));

        // ------------------------------------------------------------------ content

        public void SetImage(DecodedImage img, bool keepZoom)
        {
            bool keep = keepZoom && !_isFit && _img != null;
            double relX = 0.5, relY = 0.5;
            if (keep)
            {
                relX = (ViewW / 2 - _ox) / (_w * _zoom);
                relY = (ViewH / 2 - _oy) / (_h * _zoom);
            }
            _img = img;
            _w = img.Width; _h = img.Height;
            _message = null;
            _animating = false;
            if (keep)
            {
                _zoom = Math.Clamp(_zoom, FitZoom, MaxZoom);
                _isFit = Math.Abs(_zoom - FitZoom) < 1e-6;
                _ox = ViewW / 2 - relX * _w * _zoom;
                _oy = ViewH / 2 - relY * _h * _zoom;
                Clamp(ref _ox, ref _oy, _zoom);
            }
            else ApplyFit();
            UpdateCursor();
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        /// <summary>Shows a temporary low-resolution placeholder while the real image decodes.</summary>
        public void SetPlaceholder(ImageSource thumb)
        {
            _img = null; _w = _h = 0;
            _placeholder = thumb;
            _message = null;
            _animating = false;
            UpdateCursor();
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        public void SetMessage(string message)
        {
            _img = null; _w = _h = 0;
            _placeholder = null;
            _message = message;
            UpdateCursor();
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        public void Clear() => SetMessage(null);

        /// <summary>A freshly computed fit bitmap for the current image.</summary>
        public void RefreshFit() => InvalidateVisual();

        // ------------------------------------------------------------------ zoom commands

        public void ToggleZoom(Point? anchorDip = null)
        {
            if (_img == null) return;
            if (_isFit && FitZoom < 0.999) ZoomTo(1.0, anchorDip);
            else ZoomToFit();
        }

        public void ZoomToFit()
        {
            if (_img == null) return;
            double z = FitZoom;
            AnimateTo(z, (ViewW - _w * z) / 2, (ViewH - _h * z) / 2, fit: true);
        }

        public void ZoomTo(double zoom, Point? anchorDip = null)
        {
            if (_img == null) return;
            zoom = Math.Clamp(zoom, FitZoom, MaxZoom);
            // keep the anchor point (default: view centre) steady
            double ax = anchorDip.HasValue ? anchorDip.Value.X * _dpi : ViewW / 2;
            double ay = anchorDip.HasValue ? anchorDip.Value.Y * _dpi : ViewH / 2;
            double z0 = _animating ? _z1 : _zoom, x0 = _animating ? _x1 : _ox, y0 = _animating ? _y1 : _oy;
            double ix = (ax - x0) / z0, iy = (ay - y0) / z0;
            double nx = ax - ix * zoom, ny = ay - iy * zoom;
            bool fit = Math.Abs(zoom - FitZoom) < 1e-6;
            AnimateTo(zoom, nx, ny, fit);
        }

        public void ZoomStep(double factor, Point? anchorDip = null)
        {
            if (_img == null) return;
            double current = _animating ? _z1 : _zoom;
            double target = current * factor;
            // snap to 100% when passing through it
            if ((current < 1 && target > 1) || (current > 1 && target < 1)) target = 1;
            ZoomTo(target, anchorDip);
        }

        void ApplyFit()
        {
            _isFit = true;
            _zoom = FitZoom;
            _ox = Math.Round((ViewW - _w * _zoom) / 2);
            _oy = Math.Round((ViewH - _h * _zoom) / 2);
        }

        void Clamp(ref double ox, ref double oy, double zoom)
        {
            double w = _w * zoom, h = _h * zoom;
            ox = w <= ViewW ? (ViewW - w) / 2 : Math.Clamp(ox, ViewW - w, 0);
            oy = h <= ViewH ? (ViewH - h) / 2 : Math.Clamp(oy, ViewH - h, 0);
        }

        void AnimateTo(double zoom, double ox, double oy, bool fit)
        {
            Clamp(ref ox, ref oy, zoom);
            _z0 = _zoom; _x0 = _ox; _y0 = _oy;
            _z1 = zoom; _x1 = Math.Round(ox); _y1 = Math.Round(oy);
            _isFit = fit;
            if (!_animating)
            {
                _animating = true;
                CompositionTarget.Rendering += OnFrame;
            }
            _animClock.Restart();
            UpdateCursor();
            ViewChanged?.Invoke();
        }

        void OnFrame(object sender, EventArgs e)
        {
            double t = Math.Min(1.0, _animClock.Elapsed.TotalMilliseconds / AnimMs);
            double k = 1 - Math.Pow(1 - t, 3); // ease-out cubic
            _zoom = Math.Exp(Math.Log(_z0) + (Math.Log(_z1) - Math.Log(_z0)) * k);
            _ox = _x0 + (_x1 - _x0) * k;
            _oy = _y0 + (_y1 - _y0) * k;
            if (t >= 1 || !_animating)
            {
                _zoom = _z1; _ox = _x1; _oy = _y1;
                _animating = false;
                CompositionTarget.Rendering -= OnFrame;
                ViewChanged?.Invoke();
            }
            InvalidateVisual();
        }

        // ------------------------------------------------------------------ layout & render

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            _dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (_img != null)
            {
                if (_isFit) ApplyFit(); else Clamp(ref _ox, ref _oy, _zoom);
                _animating = false;
                CompositionTarget.Rendering -= OnFrame;
            }
            FitBoxChanged?.Invoke();
            ViewChanged?.Invoke();
            InvalidateVisual();
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            _dpi = newDpi.DpiScaleX;
            if (_img != null && _isFit) ApplyFit();
            FitBoxChanged?.Invoke();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // hit testing
            if (_img != null)
            {
                var fit = _img.Fit;
                double dw = _w * _zoom, dh = _h * _zoom;
                BitmapSource bmp;
                Rect r;
                BitmapScalingMode mode;
                if (!_animating && fit != null && Math.Abs(fit.PixelWidth - dw) <= 1.5 && Math.Abs(fit.PixelHeight - dh) <= 1.5)
                {
                    // pre-scaled copy, drawn pixel-for-pixel
                    bmp = fit;
                    double x = Math.Round((ViewW - fit.PixelWidth) / 2), y = Math.Round((ViewH - fit.PixelHeight) / 2);
                    if (!_isFit) { x = Math.Round(_ox); y = Math.Round(_oy); }
                    r = new Rect(x / _dpi, y / _dpi, fit.PixelWidth / _dpi, fit.PixelHeight / _dpi);
                    mode = BitmapScalingMode.NearestNeighbor;
                }
                else
                {
                    bmp = _img.Full;
                    double x = _ox, y = _oy;
                    if (Math.Abs(_zoom - 1) < 1e-6) { x = Math.Round(x); y = Math.Round(y); }
                    r = new Rect(x / _dpi, y / _dpi, dw / _dpi, dh / _dpi);
                    mode = _zoom >= 0.999 ? BitmapScalingMode.NearestNeighbor
                         : _animating ? BitmapScalingMode.Linear : BitmapScalingMode.HighQuality;
                }
                var dg = new DrawingGroup();
                RenderOptions.SetBitmapScalingMode(dg, mode);
                using (var c = dg.Open()) c.DrawImage(bmp, r);
                dc.DrawDrawing(dg);
            }
            else if (_placeholder != null && _placeholder.Width > 0)
            {
                double pw = _placeholder.Width, ph = _placeholder.Height;
                double s = Math.Min(ActualWidth / pw, ActualHeight / ph);
                var r = new Rect((ActualWidth - pw * s) / 2, (ActualHeight - ph * s) / 2, pw * s, ph * s);
                var dg = new DrawingGroup();
                RenderOptions.SetBitmapScalingMode(dg, BitmapScalingMode.HighQuality);
                using (var c = dg.Open()) c.DrawImage(_placeholder, r);
                dc.DrawDrawing(dg);
            }
            else if (!string.IsNullOrEmpty(_message))
            {
                var ft = new FormattedText(_message, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    15, new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)), VisualTreeHelper.GetDpi(this).PixelsPerDip)
                { TextAlignment = TextAlignment.Center, MaxTextWidth = Math.Max(50, ActualWidth - 80) };
                dc.DrawText(ft, new Point((ActualWidth - ft.MaxTextWidth) / 2, (ActualHeight - ft.Height) / 2));
            }
        }

        // ------------------------------------------------------------------ mouse

        bool CanPan => _img != null && (_w * _zoom > ViewW + 0.5 || _h * _zoom > ViewH + 0.5);

        void UpdateCursor() => Cursor = _img == null ? Cursors.Arrow : CanPan ? Cursors.SizeAll : Cursors.Hand;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (_img == null) return;
            _mouseDown = true;
            _dragging = false;
            _downClicks = e.ClickCount;
            _downPos = e.GetPosition(this);
            _downOx = _ox; _downOy = _oy;
            CaptureMouse();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_mouseDown || _img == null) return;
            var p = e.GetPosition(this);
            var d = p - _downPos;
            if (!_dragging && d.Length > 4) _dragging = true;
            if (_dragging && CanPan)
            {
                if (_animating) { _animating = false; CompositionTarget.Rendering -= OnFrame; }
                double ox = _downOx + d.X * _dpi, oy = _downOy + d.Y * _dpi;
                Clamp(ref ox, ref oy, _zoom);
                _ox = ox; _oy = oy;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!_mouseDown) return;
            _mouseDown = false;
            ReleaseMouseCapture();
            if (!_dragging && _downClicks == 1) ToggleZoom(e.GetPosition(this));
            _dragging = false;
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_img == null) return;
            ZoomStep(Math.Pow(1.0018, e.Delta), e.GetPosition(this));
            e.Handled = true;
        }
    }
}
