using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace EnigmaControl;

public sealed class SnapCanvas : FrameworkElement
{
    private sealed record Mark(string Tool, Point From, Point To, int Number);
    private readonly List<Mark> _marks = [];
    private BitmapSource? _source;
    private Mark? _pending;
    private double _scale = 1;
    private double _offsetX, _offsetY;

    internal string Tool { get; set; } = "Arrow";
    internal bool HasEdits => _marks.Count > 0;
    internal void SetImage(BitmapSource? image)
    {
        _source = image;
        _marks.Clear();
        _pending = null;
        InvalidateVisual();
    }

    internal void Undo()
    {
        if (_marks.Count == 0) return;
        _marks.RemoveAt(_marks.Count - 1);
        InvalidateVisual();
    }

    internal BitmapSource? RenderImage()
    {
        if (_source is null) return null;
        if (_marks.Count == 0) return _source;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen()) DrawImage(drawing, false);
        var full = new RenderTargetBitmap(_source.PixelWidth, _source.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        full.Render(visual);
        var crop = _marks.LastOrDefault(mark => mark.Tool == "Crop");
        if (crop is null) { full.Freeze(); return full; }
        var rectangle = new Rect(crop.From, crop.To);
        var x = Math.Clamp((int)rectangle.X, 0, full.PixelWidth - 1);
        var y = Math.Clamp((int)rectangle.Y, 0, full.PixelHeight - 1);
        var width = Math.Clamp((int)Math.Ceiling(rectangle.Width), 1, full.PixelWidth - x);
        var height = Math.Clamp((int)Math.Ceiling(rectangle.Height), 1, full.PixelHeight - y);
        var edited = new CroppedBitmap(full, new Int32Rect(x, y, width, height));
        edited.Freeze();
        return edited;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var client = new Rect(0, 0, ActualWidth, ActualHeight);
        drawing.DrawRectangle(Brushes.Transparent, null, client);
        if (_source is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        _scale = Math.Min(ActualWidth / _source.PixelWidth, ActualHeight / _source.PixelHeight);
        _offsetX = (ActualWidth - _source.PixelWidth * _scale) / 2;
        _offsetY = (ActualHeight - _source.PixelHeight * _scale) / 2;
        drawing.PushTransform(new MatrixTransform(_scale, 0, 0, _scale, _offsetX, _offsetY));
        DrawImage(drawing, true);
        drawing.Pop();
    }

    private void DrawImage(DrawingContext context, bool preview)
    {
        var source = _source!;
        var bounds = new Rect(0, 0, source.PixelWidth, source.PixelHeight);
        context.PushClip(new RectangleGeometry(bounds));
        context.DrawImage(source, bounds);
        foreach (var mark in _marks)
            if (mark.Tool != "Crop" || preview) DrawMark(context, mark, source.PixelWidth);
        if (preview && _pending is { } pending) DrawMark(context, pending, source.PixelWidth);
        context.Pop();
    }

    private static readonly Brush Gold = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 210, 0));

    private static void DrawMark(DrawingContext context, Mark mark, int width)
    {
        var thickness = Math.Clamp(width / 400d, 3, 11);
        var pen = new Pen(Gold, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var box = new Rect(mark.From, mark.To);
        switch (mark.Tool)
        {
            case "Redact":
                context.DrawRectangle(Brushes.Black, null, box);
                break;
            case "Box":
                context.DrawRectangle(null, pen, box);
                break;
            case "Crop":
                pen.DashStyle = DashStyles.Dash;
                context.DrawRectangle(null, pen, box);
                break;
            case "Number":
                var radius = thickness * 4;
                context.DrawEllipse(Gold, new Pen(Brushes.Black, thickness / 2), mark.From, radius, radius);
                var number = new FormattedText(mark.Number.ToString(), CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), radius * 1.3, Brushes.Black, 1);
                context.DrawText(number, new Point(mark.From.X - number.Width / 2, mark.From.Y - number.Height / 2));
                break;
            default:
                var delta = mark.To - mark.From;
                if (delta.Length < 2) break;
                delta.Normalize();
                var side = new Vector(-delta.Y, delta.X);
                context.DrawLine(pen, mark.From, mark.To);
                context.DrawLine(pen, mark.To, mark.To - delta * thickness * 5 + side * thickness * 2.5);
                context.DrawLine(pen, mark.To, mark.To - delta * thickness * 5 - side * thickness * 2.5);
                break;
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (_source is null || !CaptureMouse()) return;
        var point = Map(e.GetPosition(this));
        _pending = new Mark(Tool, point, point, _marks.Count(mark => mark.Tool == "Number") + 1);
        InvalidateVisual();
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        if (_source is null || _pending is null) return;
        _pending = _pending with { To = Map(e.GetPosition(this)) };
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_pending is not { } mark) return;
        _pending = null;
        if (mark.Tool == "Number" || (mark.To - mark.From).Length >= 3) _marks.Add(mark);
        ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        _pending = null;
        InvalidateVisual();
    }

    private Point Map(Point point) => new(
        Math.Clamp((point.X - _offsetX) / _scale, 0, _source!.PixelWidth),
        Math.Clamp((point.Y - _offsetY) / _scale, 0, _source!.PixelHeight));
}
