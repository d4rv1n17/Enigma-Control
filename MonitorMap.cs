using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;
using ScreenLayout = EnigmaControl.DisplayRotation.ScreenLayout;

namespace EnigmaControl;

public sealed class MonitorMap : FrameworkElement
{
    private ScreenLayout[] _screens = [];
    private Point _origin, _pointer;
    private double _scale = 1;
    private ScreenLayout? _drag;
    private bool _moved;
    private string? _selected;
    private const int SnapDistance = 24;
    internal bool AnimateSelection { get; set; }

    private static readonly DependencyProperty SelectionPulseProperty = DependencyProperty.Register(
        "SelectionPulse", typeof(double), typeof(MonitorMap), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    internal IReadOnlyList<ScreenLayout> Screens => _screens;
    internal event Action? Edited;
    internal event Action<string>? Selected;
    internal bool Busy => _drag is not null;

    public MonitorMap() => Focusable = true;

    internal void ShowLayout(IEnumerable<ScreenLayout> screens, string? selected)
    {
        _screens = screens.ToArray();
        _selected = selected;
        InvalidateVisual();
    }

    internal void Select(string? device)
    {
        var changed = _selected != device;
        _selected = device;
        if (changed && AnimateSelection)
            BeginAnimation(SelectionPulseProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(350))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        InvalidateVisual();
    }

    internal void SetMode(ScreenLayout screen, DisplayModeSnapshot mode)
    {
        var index = Array.FindIndex(_screens, item => item.Device == screen.Device);
        if (index < 0) return;
        _screens[index] = screen with { Mode = mode };
        InvalidateVisual();
        Edited?.Invoke();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var canvas = new Rect(0, 0, ActualWidth, ActualHeight);
        drawing.DrawRoundedRectangle(Brush("#121111"), new Pen(Brush("#302D2B"), 1), canvas, 12, 12);
        if (_screens.Length == 0 || ActualWidth <= 50 || ActualHeight <= 50) return;

        drawing.PushClip(new RectangleGeometry(canvas, 12, 12));
        for (var y = 17; y < ActualHeight; y += 17)
            for (var x = 17; x < ActualWidth; x += 17)
                drawing.DrawEllipse(Brush("#252321"), null, new Point(x, y), .75, .75);

        if (_drag is null)
        {
            var union = _screens.Select(s => s.Bounds).Aggregate(System.Drawing.Rectangle.Union);
            _scale = Math.Min((ActualWidth - 48) / union.Width, (ActualHeight - 46) / union.Height);
            _origin = new Point((ActualWidth - union.Width * _scale) / 2 - union.X * _scale,
                (ActualHeight - union.Height * _scale) / 2 - union.Y * _scale);
        }

        foreach (var entry in _screens.Select((screen, index) => (screen, index))
                     .OrderBy(entry => entry.screen.Device == _selected))
        {
            var screen = entry.screen;
            var rect = Tile(screen);
            var active = screen.Device == _selected;
            var accent = Brush("#F4CC0C");
            var pulse = (double)GetValue(SelectionPulseProperty);
            if (active && pulse > 0)
            {
                var halo = rect;
                halo.Inflate(4, 4);
                drawing.PushOpacity(pulse * .32);
                drawing.DrawRoundedRectangle(null, new Pen(accent, 2), halo, 10, 10);
                drawing.Pop();
            }
            drawing.DrawRoundedRectangle(Brush(active ? "#352C07" : "#232120"),
                new Pen(active ? accent : Brush("#514C47"), active ? 2 : 1),
                rect, 7, 7);
            var color = active ? accent : MediaBrushes.White;
            Write(drawing, (entry.index + 1).ToString(), rect, Math.Clamp(rect.Height * .23, 9, 30), color, rect.Height >= 63 ? -7 : 0);
            if (rect.Height >= 63 && rect.Width >= 80)
            {
                var label = screen.Primary ? UiLanguage.T("Primary") : $"{screen.Mode.Width} × {screen.Mode.Height}";
                Write(drawing, label, rect, 10, Brush("#BCBCBC"), 15);
            }
        }
        drawing.Pop();
    }

    private static readonly Dictionary<string, MediaBrush> BrushesByHex = new();
    private static MediaBrush Brush(string hex)
    {
        if (BrushesByHex.TryGetValue(hex, out var existing)) return existing;
        var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex)!;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return BrushesByHex[hex] = brush;
    }

    private void Write(DrawingContext drawing, string label, Rect rect, double size, MediaBrush brush, double offset)
    {
        var text = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture, System.Windows.FlowDirection.LeftToRight,
            new Typeface("Segoe UI Variable Text"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (text.Width > rect.Width - 4) return;
        drawing.DrawText(text, new Point(rect.X + (rect.Width - text.Width) / 2, rect.Y + (rect.Height - text.Height) / 2 + offset));
    }

    private Rect Tile(ScreenLayout s) => new(_origin.X + s.Mode.X * _scale, _origin.Y + s.Mode.Y * _scale,
        s.Mode.Width * _scale, s.Mode.Height * _scale);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var point = e.GetPosition(this);
        var hit = _screens.OrderByDescending(s => s.Device == _selected).FirstOrDefault(s => Tile(s).Contains(point));
        if (hit is null) return;
        Focus();
        Select(hit.Device);
        Selected?.Invoke(hit.Device);
        if (!CaptureMouse()) return;
        _pointer = point;
        _drag = hit;
        _moved = false;
        e.Handled = true;
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        var point = e.GetPosition(this);
        if (_drag is not { } screen)
        {
            Cursor = _screens.Any(s => Tile(s).Contains(point)) ? System.Windows.Input.Cursors.SizeAll : System.Windows.Input.Cursors.Arrow;
            return;
        }

        var delta = point - _pointer;
        if (!_moved && delta.Length < 3) return;
        _moved = true;
        var x = screen.Mode.X + (int)Math.Round(delta.X / _scale);
        var y = screen.Mode.Y + (int)Math.Round(delta.Y / _scale);
        Move(screen, x, y, !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        ReleaseMouseCapture();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        _drag = null;
        InvalidateVisual();
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        var screen = _screens.FirstOrDefault(s => s.Device == _selected);
        if (screen is null) return;
        var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        var (x, y) = e.Key switch
        {
            Key.Left => (-step, 0), Key.Right => (step, 0),
            Key.Up => (0, -step), Key.Down => (0, step), _ => (0, 0)
        };
        if (x == 0 && y == 0) return;
        Move(screen, screen.Mode.X + x, screen.Mode.Y + y, false);
        e.Handled = true;
    }

    internal void Move(ScreenLayout screen, int x, int y, bool snap)
    {
        var w = (int)screen.Mode.Width;
        var h = (int)screen.Mode.Height;
        var other = _screens.Where(s => s.Device != screen.Device).Select(s => s.Bounds).ToArray();
        if (snap)
        {
            x = Snap(x, other.Where(r => y < r.Bottom + SnapDistance && y + h > r.Top - SnapDistance)
                .SelectMany(r => new[] { r.Left - w, r.Right, r.Left, r.Right - w }));
            y = Snap(y, other.Where(r => x <= r.Right + SnapDistance && x + w >= r.Left - SnapDistance)
                .SelectMany(r => new[] { r.Top - h, r.Bottom, r.Top, r.Bottom - h }));
        }
        var index = Array.FindIndex(_screens, s => s.Device == screen.Device);
        if (index < 0) return;
        SetMode(screen, _screens[index].Mode with { X = x, Y = y });
    }

    private static int Snap(int value, IEnumerable<int> candidates) =>
        candidates.Where(candidate => Math.Abs(candidate - value) <= SnapDistance)
            .OrderBy(candidate => Math.Abs(candidate - value)).DefaultIfEmpty(value).First();

    internal static bool IsConnected(IReadOnlyList<ScreenLayout> layout)
    {
        if (layout.Count < 2) return true;
        for (var i = 0; i < layout.Count; i++)
            for (var j = i + 1; j < layout.Count; j++)
                if (layout[i].Bounds.IntersectsWith(layout[j].Bounds)) return false;

        var reached = new HashSet<int> { 0 };
        var pending = new Queue<int>();
        pending.Enqueue(0);
        while (pending.TryDequeue(out var index))
            for (var j = 0; j < layout.Count; j++)
                if (Touches(layout[index].Bounds, layout[j].Bounds) && reached.Add(j))
                    pending.Enqueue(j);
        return reached.Count == layout.Count;
    }

    private static bool Touches(System.Drawing.Rectangle a, System.Drawing.Rectangle b) =>
        ((a.Right == b.Left || b.Right == a.Left) && a.Top < b.Bottom && b.Top < a.Bottom) ||
        ((a.Bottom == b.Top || b.Bottom == a.Top) && a.Left < b.Right && b.Left < a.Right);
}
