using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace EnigmaControl;

internal static class ScreenRegionPicker
{
    internal enum Mode { Area, Window, Monitor, AllDisplays }

    internal static async Task<Drawing.Rectangle?> PickAsync(BitmapSource desktop, Drawing.Rectangle desktopBounds,
        IReadOnlyList<Drawing.Rectangle> displays, string hint, Brush accent, System.Windows.Media.FontFamily font,
        IReadOnlyList<Drawing.Rectangle>? windows = null, string? actionLabel = null,
        Mode initialMode = Mode.Area, Drawing.Rectangle? initialTarget = null)
    {
        var completion = new TaskCompletionSource<Drawing.Rectangle?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlays = new List<(Window Window, Canvas Canvas, System.Windows.Shapes.Rectangle Outline, RectangleGeometry Cutout)>();
        var mode = Mode.Area;
        var labels = new List<TextBlock>();
        var modeButtons = new List<(Mode Mode, ToggleButton Button)>();
        Drawing.Point? anchor = null;
        var keyboardTarget = Drawing.Rectangle.Empty;
        var cursor = Forms.Cursor.Position;
        Window? first = null;

        Drawing.Rectangle Selection(Drawing.Point start, Drawing.Point end) => Drawing.Rectangle.FromLTRB(
            Math.Clamp(Math.Min(start.X, end.X), desktopBounds.Left, desktopBounds.Right),
            Math.Clamp(Math.Min(start.Y, end.Y), desktopBounds.Top, desktopBounds.Bottom),
            Math.Clamp(Math.Max(start.X, end.X), desktopBounds.Left, desktopBounds.Right),
            Math.Clamp(Math.Max(start.Y, end.Y), desktopBounds.Top, desktopBounds.Bottom));

        void UpdateOutline(Drawing.Rectangle bounds)
        {
            foreach (var (_, canvas, outline, cutout) in overlays)
            {
                if (bounds.Width <= 0 || bounds.Height <= 0)
                {
                    outline.Visibility = Visibility.Collapsed;
                    cutout.Rect = Rect.Empty;
                    continue;
                }
                // Keeping the full outline on each clipped canvas avoids drawing borders along display seams.
                var topLeft = canvas.PointFromScreen(new System.Windows.Point(bounds.Left, bounds.Top));
                var bottomRight = canvas.PointFromScreen(new System.Windows.Point(bounds.Right, bounds.Bottom));
                Canvas.SetLeft(outline, topLeft.X);
                Canvas.SetTop(outline, topLeft.Y);
                outline.Width = bottomRight.X - topLeft.X;
                outline.Height = bottomRight.Y - topLeft.Y;
                outline.Visibility = Visibility.Visible;
                cutout.Rect = Rect.Intersect(new Rect(canvas.RenderSize), new Rect(topLeft, bottomRight));
            }
            foreach (var label in labels)
                label.Text = anchor is not null && bounds.Width > 0 && bounds.Height > 0 ? $"{bounds.Width} × {bounds.Height} px" : ModeHint();
        }

        string ModeHint() => mode switch
        {
            Mode.Window => UiLanguage.T("QuickWindowHint"),
            Mode.Monitor => UiLanguage.T("QuickMonitorHint"),
            Mode.AllDisplays => UiLanguage.T("PickerAllHint"),
            _ => hint
        };

        Drawing.Rectangle TargetAt(Drawing.Point position) => mode switch
        {
            Mode.AllDisplays => desktopBounds,
            Mode.Monitor => displays.FirstOrDefault(display => display.Contains(position)),
            _ => windows?.FirstOrDefault(window => window.Contains(position)) ?? Drawing.Rectangle.Empty
        };

        void SelectMode(Mode selection, Drawing.Rectangle? target = null)
        {
            mode = selection;
            foreach (var (value, button) in modeButtons)
                button.IsChecked = value == mode;
            keyboardTarget = target ?? (mode == Mode.Area ? Drawing.Rectangle.Empty : TargetAt(Forms.Cursor.Position));
            UpdateOutline(keyboardTarget);
        }

        void AddMode(Mode value, ToggleButton button)
        {
            modeButtons.Add((value, button));
            button.Click += (_, _) => SelectMode(value);
        }

        try
        {
            foreach (var display in displays)
            {
                var outline = new System.Windows.Shapes.Rectangle { Stroke = accent, StrokeThickness = 2,
                    Visibility = Visibility.Collapsed, IsHitTestVisible = false };
                var canvas = new Canvas { Cursor = System.Windows.Input.Cursors.Cross, Background = Brushes.Transparent,
                    ClipToBounds = true, Focusable = true, Children = { outline } };
                var label = new TextBlock { Text = hint, FontFamily = font, FontSize = 13, Foreground = Brushes.White,
                    TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
                var caption = new Border { Background = new SolidColorBrush(Color.FromRgb(24, 23, 21)), BorderBrush = new SolidColorBrush(Color.FromRgb(101, 81, 43)),
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(13, 7, 13, 7),
                    Margin = new Thickness(14, 6, 14, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    IsHitTestVisible = false, Child = label };
                var backdrop = new System.Windows.Controls.Image { Source = DesktopCapture.Crop(desktop, desktopBounds, display),
                    Stretch = Stretch.Fill, IsHitTestVisible = false };
                var dimBounds = new RectangleGeometry();
                var cutout = new RectangleGeometry(Rect.Empty);
                var dimmer = new System.Windows.Shapes.Path { Fill = new SolidColorBrush(Color.FromArgb(136, 0, 0, 0)), IsHitTestVisible = false,
                    ClipToBounds = true, Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { dimBounds, cutout } } };
                canvas.SizeChanged += (_, e) => dimBounds.Rect = new Rect(e.NewSize);
                FrameworkElement tools = caption;
                if (actionLabel is not null)
                {
                    var toolbar = new SnapPickerToolbar();
                    toolbar.ActionText.Text = actionLabel;
                    toolbar.CancelButton.Click += (_, _) => completion.TrySetResult(null);
                    toolbar.AllButton.Click += (_, _) => completion.TrySetResult(desktopBounds);
                    AddMode(Mode.Area, toolbar.AreaButton);
                    AddMode(Mode.Window, toolbar.WindowButton);
                    AddMode(Mode.Monitor, toolbar.MonitorButton);
                    modeButtons.Add((Mode.AllDisplays, toolbar.AllButton));
                    label = toolbar.StatusText;
                    tools = toolbar;
                }
                labels.Add(label);
                tools.VerticalAlignment = VerticalAlignment.Top;
                tools.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                tools.Margin = new Thickness(12, 16, 12, 0);
                var grid = new Grid { Children = { backdrop, dimmer, canvas, tools } };
                var window = new Window { Title = "Enigma Snap", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                    WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
                    Width = display.Width, Height = display.Height, Background = Brushes.Black, FontFamily = font, Content = grid };
                overlays.Add((window, canvas, outline, cutout));
                if (display.Contains(cursor)) first = window;
                window.SourceInitialized += (_, _) => DesktopCapture.Place(window, display);
                window.Loaded += (_, _) => DesktopCapture.Place(window, display);
                window.Closed += (_, _) =>
                {
                    overlays.Remove((window, canvas, outline, cutout));
                    completion.TrySetResult(null);
                };
                window.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key == Key.Escape) completion.TrySetResult(null);
                    else if (actionLabel is null || anchor is not null) return;
                    else if (e.Key is Key.D1 or Key.NumPad1) SelectMode(Mode.Area);
                    else if (e.Key is Key.D2 or Key.NumPad2) SelectMode(Mode.Window);
                    else if (e.Key is Key.D3 or Key.NumPad3) SelectMode(Mode.Monitor);
                    else if (e.Key is Key.D4 or Key.NumPad4) completion.TrySetResult(desktopBounds);
                    else if (e.Key == Key.Enter && Keyboard.FocusedElement == canvas && !keyboardTarget.IsEmpty) completion.TrySetResult(keyboardTarget);
                    else return;
                    e.Handled = true;
                };
                Drawing.Point EventPosition(MouseEventArgs e)
                {
                    var point = canvas.PointToScreen(e.GetPosition(canvas));
                    return new Drawing.Point((int)Math.Round(point.X), (int)Math.Round(point.Y));
                }
                canvas.MouseLeftButtonDown += (_, e) =>
                {
                    var position = EventPosition(e);
                    canvas.Focus();
                    if (mode != Mode.Area)
                    {
                        var target = TargetAt(position);
                        if (!target.IsEmpty) completion.TrySetResult(target);
                    }
                    else if (canvas.CaptureMouse()) anchor = position;
                    e.Handled = true;
                };
                canvas.MouseMove += (_, e) =>
                {
                    if (anchor is { } start && canvas.IsMouseCaptured) UpdateOutline(Selection(start, EventPosition(e)));
                    else if (mode != Mode.Area)
                    {
                        keyboardTarget = TargetAt(EventPosition(e));
                        UpdateOutline(keyboardTarget);
                    }
                };
                canvas.MouseLeftButtonUp += (_, e) =>
                {
                    if (anchor is not { } start || !canvas.IsMouseCaptured) return;
                    var selection = Selection(start, EventPosition(e));
                    canvas.ReleaseMouseCapture();
                    if (selection.Width >= 3 && selection.Height >= 3) completion.TrySetResult(selection);
                };
                canvas.LostMouseCapture += (_, _) => { anchor = null; UpdateOutline(Drawing.Rectangle.Empty); };
                window.Show();
            }

            if (overlays.Count == 0) return null;
            var active = overlays.FirstOrDefault(item => item.Window == first);
            if (active.Window is null) active = overlays[0];
            active.Window.Activate();
            active.Canvas.Focus();
            SelectMode(initialMode, initialTarget);
            return await completion.Task;
        }

        finally
        {
            foreach (var (window, _, _, _) in overlays.ToArray()) window.Close();
        }
    }
}
