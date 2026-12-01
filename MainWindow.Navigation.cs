using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace EnigmaControl;

public partial class MainWindow
{
    private FrameworkElement? _currentPage;

    private void CenterOnPrimaryDisplay()
    {
        var screen = System.Windows.Forms.Screen.PrimaryScreen;
        if (screen is null) return;

        const uint noSize = 1, noZOrder = 4, noActivate = 16;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var area = screen.WorkingArea;
        if (!System.Windows.Forms.Screen.FromHandle(hwnd).Primary)
            SetWindowPos(hwnd, IntPtr.Zero, area.Left + 12, area.Top + 12, 0, 0, noSize | noZOrder | noActivate);

        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        MinWidth = Math.Min(MinWidth, area.Width / dpi.DpiScaleX);
        MinHeight = Math.Min(MinHeight, area.Height / dpi.DpiScaleY);
        Width = Math.Max(MinWidth, Math.Min(1240, (area.Width - 32) / dpi.DpiScaleX));
        Height = Math.Max(MinHeight, Math.Min(850, (area.Height - 32) / dpi.DpiScaleY));
        var width = (int)Math.Round(Width * dpi.DpiScaleX);
        var height = (int)Math.Round(Height * dpi.DpiScaleY);
        SetWindowPos(hwnd, IntPtr.Zero, area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, 0, 0,
            noSize | noZOrder | noActivate);
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => Navigate(HomePage, NavHome);

    private void OpenCaptureHistory_Click(object sender, RoutedEventArgs e)
    {
        Navigate(SnapPage, NavSnap);
        JumpToSection(SnapHistoryHeading);
    }

    private void OpenOverlay_Click(object sender, RoutedEventArgs e) => ToggleOverlay();

    private void JumpToSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: FrameworkElement target }) JumpToSection(target);
    }

    private void JumpToSection(FrameworkElement target)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_currentPage is null || !target.IsVisible || !_currentPage.IsAncestorOf(target)) return;
            DependencyObject? ancestor = VisualTreeHelper.GetParent(target);
            while (ancestor is not null && ancestor is not ScrollViewer)
                ancestor = VisualTreeHelper.GetParent(ancestor);
            if (ancestor is ScrollViewer scroll)
            {
                var top = target.TranslatePoint(new System.Windows.Point(), scroll).Y;
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset + top - 16);
            }
        });
    }
}
