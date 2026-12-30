using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Day8.Launcher.App
{
    /// <summary>
    /// The map of a made world: the wheel zooms in on the point under the mouse, dragging moves it, a click picks a
    /// building. Town names and the footprints of buildings are drawn on top, so they stay sharp at every zoom.
    /// </summary>
    internal sealed class MapView : Control
    {
        public const double MaxZoom = 40;
        private static readonly IBrush Text = Brush.Parse("#f4eee2"), Shade = Brush.Parse("#c0100c09");
        private static readonly IPen House = new Pen(Brush.Parse("#e9ddcb"), 1), Trader = new Pen(Brush.Parse("#e3561a"), 2), Under = new Pen(Brush.Parse("#f4eee2"), 2), Chosen = new Pen(Brush.Parse("#f2c14e"), 3);

        private static readonly IBrush Dot = Brush.Parse("#c0e9ddcb"), TraderFill = Brush.Parse("#e3561a"), StationFill = Brush.Parse("#f2c14e");
        private static readonly IPen Edge = new Pen(Brush.Parse("#14100d"), 2), RailEdge = new Pen(Brush.Parse("#14100d"), 4), RailLight = new Pen(Brush.Parse("#f4eee2"), 2, new DashStyle(new double[] { 2.4, 2 }, 0));

        private Bitmap _map; private int _size;
        private List<MapPlace> _places = new List<MapPlace>();
        private List<MapTown> _towns = new List<MapTown>();
        private MapRails _rails;
        private double _zoom = 1, _x = 0.5, _y = 0.5;      // what part of the map lies in the middle, 0 to 1 from the top left
        private MapPlace _under, _chosen; private Point? _down; private Point _last; private bool _moved;

        /// <summary>A building was picked, or none (a click beside them).</summary>
        public event Action<MapPlace> Picked;

        public MapView() { ClipToBounds = true; Focusable = true; }

        public void Show(Bitmap map, int size) { _map = map; _size = size; InvalidateVisual(); }
        public void Show(List<MapPlace> places, List<MapTown> towns, MapRails rails) { _places = places; _towns = towns; _rails = rails; InvalidateVisual(); }

        /// <summary>For --screenshot: zooms in on the first building with this name and picks it.</summary>
        public void ShowSample(string id, double zoom)
        {
            var p = _places.FirstOrDefault(x => x.Id == id) ?? _places.FirstOrDefault();
            if (p == null) return;
            _zoom = zoom; _x = (p.X + _size / 2.0) / _size; _y = 1 - (p.Z + _size / 2.0) / _size; _chosen = p;
            Keep(); InvalidateVisual(); Picked?.Invoke(p);
        }

        /// <summary>Zooms in or out around the middle of the page.</summary>
        public void Zoom(double by) => ZoomAt(new Point(Bounds.Width / 2, Bounds.Height / 2), by);

        public void Whole() { _zoom = 1; _x = _y = 0.5; InvalidateVisual(); }

        private double Side => Math.Max(1, Math.Min(Bounds.Width, Bounds.Height) - 12) * _zoom;
        private Rect MapRect() => new Rect(Bounds.Width / 2 - _x * Side, Bounds.Height / 2 - _y * Side, Side, Side);
        private Point At(double x, double z) { var r = MapRect(); return new Point(r.X + (x + _size / 2.0) / _size * r.Width, r.Y + (1 - (z + _size / 2.0) / _size) * r.Height); }
        private (double x, double z) World(Point p) { var r = MapRect(); return ((p.X - r.X) / r.Width * _size - _size / 2.0, (1 - (p.Y - r.Y) / r.Height) * _size - _size / 2.0); }

        private void ZoomAt(Point p, double by)
        {
            if (_map == null) return;
            var r = MapRect(); double fx = (p.X - r.X) / r.Width, fy = (p.Y - r.Y) / r.Height;
            _zoom = Math.Clamp(_zoom * by, 1, MaxZoom);
            // the same spot of the map stays under the mouse
            _x = fx - (p.X - Bounds.Width / 2) / Side; _y = fy - (p.Y - Bounds.Height / 2) / Side;
            Keep(); InvalidateVisual();
        }

        private void Keep()
        {
            double hx = Math.Min(0.5, Bounds.Width / 2 / Side), hy = Math.Min(0.5, Bounds.Height / 2 / Side);
            _x = Math.Clamp(_x, hx, 1 - hx); _y = Math.Clamp(_y, hy, 1 - hy);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e) { ZoomAt(e.GetPosition(this), Math.Pow(1.35, e.Delta.Y)); e.Handled = true; }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _down = _last = e.GetPosition(this); _moved = false; e.Pointer.Capture(this);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            var p = e.GetPosition(this);
            if (_down is Point from)
            {
                if (!_moved && Math.Abs(p.X - from.X) + Math.Abs(p.Y - from.Y) < 5) return;
                _moved = true; _x -= (p.X - _last.X) / Side; _y -= (p.Y - _last.Y) / Side; _last = p;
                Keep(); InvalidateVisual();
                return;
            }
            var under = Under_(p);
            if (under != _under) { _under = under; Cursor = new Cursor(under != null ? StandardCursorType.Hand : StandardCursorType.Arrow); InvalidateVisual(); }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            if (_down == null) return;
            _down = null; e.Pointer.Capture(null);
            if (_moved) return;
            _chosen = Under_(e.GetPosition(this));
            InvalidateVisual(); Picked?.Invoke(_chosen);
        }

        protected override void OnPointerExited(PointerEventArgs e) { if (_under != null) { _under = null; InvalidateVisual(); } }

        private MapPlace Under_(Point p)
        {
            if (_map == null || _size <= 0) return null;
            var (x, z) = World(p);
            return WorldPlaces.At(_places, x, z, 9 * _size / Side);          // nine dots on the page around the mouse
        }

        private Rect Foot(MapPlace p)
        {
            var m = At(p.X, p.Z); double k = Side / _size, w = Math.Max(5, p.Width * k), h = Math.Max(5, p.Depth * k);
            return new Rect(m.X - w / 2, m.Y - h / 2, w, h);
        }

        public override void Render(DrawingContext g)
        {
            g.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));     // so that the whole page takes the mouse
            if (_map == null || _size <= 0) return;
            using (g.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality })) g.DrawImage(_map, new Rect(_map.Size), MapRect());
            var page = new Rect(Bounds.Size);
            bool near = Side / _size > 0.35;                                 // a house is then some ten dots wide: its footprint, else a dot
            foreach (var p in _places)
            {
                if (p.Trader && !near) continue;
                if (near) { var r = Foot(p); if (page.Intersects(r)) g.DrawRectangle(null, p.Trader ? Trader : House, r); }
                else { var m = At(p.X, p.Z); if (page.Contains(m)) g.FillRectangle(Dot, new Rect(m.X - 1, m.Y - 1, 2, 2)); }
            }
            DrawRails(g);
            if (!near) foreach (var p in _places) if (p.Trader) { var m = At(p.X, p.Z); if (page.Contains(m)) g.DrawEllipse(TraderFill, Edge, m, 5, 5); }
            foreach (var t in _towns)
            {
                var m = At(t.X, t.Z);
                if (!page.Contains(m)) continue;
                Label(g, t.Name, new Point(m.X, m.Y - 9), 13, page);
            }
            if (_chosen != null) g.DrawRectangle(null, Chosen, Foot(_chosen).Inflate(2));
            if (_under != null && _down == null)
            {
                var r = Foot(_under); g.DrawRectangle(null, Under, r.Inflate(1));
                Label(g, TitleOf?.Invoke(_under) ?? _under.Id, new Point(r.Center.X, r.Y - 14), 12, page);
            }
        }

        /// <summary>The railway as maps show one: a dark line with light sleepers, and a square for each station.</summary>
        private void DrawRails(DrawingContext g)
        {
            if (_rails == null) return;
            foreach (var line in _rails.Lines)
            {
                var shape = new StreamGeometry();
                using (var c = shape.Open())
                {
                    var last = At(line[0].x, line[0].z);
                    c.BeginFigure(last, false);
                    for (int i = 1; i < line.Count; i++)
                    {
                        var p = At(line[i].x, line[i].z);
                        if (i < line.Count - 1 && Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) < 3) continue;     // no more points than there are dots
                        c.LineTo(p); last = p;
                    }
                    c.EndFigure(false);
                }
                g.DrawGeometry(null, RailEdge, shape); g.DrawGeometry(null, RailLight, shape);
            }
            foreach (var (x, z) in _rails.Stations) { var m = At(x, z); g.DrawRectangle(StationFill, Edge, new Rect(m.X - 5, m.Y - 5, 10, 10)); }
        }

        /// <summary>The name a building is shown with.</summary>
        public Func<MapPlace, string> TitleOf;

        private static void Label(DrawingContext g, string text, Point middle, double size, Rect page)
        {
            var t = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), size, Text);
            var r = new Rect(middle.X - t.Width / 2 - 5, middle.Y - t.Height / 2 - 2, t.Width + 10, t.Height + 4);
            r = r.WithX(Math.Clamp(r.X, 2, Math.Max(2, page.Width - r.Width - 2))).WithY(Math.Clamp(r.Y, 2, Math.Max(2, page.Height - r.Height - 2)));
            g.DrawRectangle(Shade, null, r, 3, 3);
            g.DrawText(t, new Point(r.X + 5, r.Y + 2));
        }
    }
}
