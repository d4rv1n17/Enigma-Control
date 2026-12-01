using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace EnigmaControl;

internal static class DesktopCapture
{
    internal sealed record Target(IntPtr Handle, string Label, string Source);
    internal sealed record Region(Drawing.Rectangle Bounds, string Source, BitmapSource? FrozenImage = null);

    internal static Target[] Windows()
    {
        var result = new List<Target>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsIconic(handle) || IsCloaked(handle) || ProcessName(handle) is "" or "EnigmaControl" or "dotnet") return true;
            var title = new StringBuilder(256);
            if (GetWindowText(handle, title, title.Capacity) > 0 && GetBounds(handle) is not null)
                result.Add(new Target(handle, title.ToString(), ProcessName(handle)));
            return true;
        }, IntPtr.Zero);
        return result.ToArray();
    }

    internal static string ProcessName(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return "";
        GetWindowThreadProcessId(handle, out var id);
        if (id == Environment.ProcessId) return "EnigmaControl";
        try { using var process = Process.GetProcessById((int)id); return process.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return ""; }
    }

    internal static Drawing.Rectangle? GetBounds(IntPtr handle)
    {
        if (handle == IntPtr.Zero || !IsWindowVisible(handle) || IsIconic(handle) || IsCloaked(handle)) return null;
        if (DwmGetWindowAttribute(handle, 9, out var rect, Marshal.SizeOf<NativeRect>()) != 0 &&
            !GetWindowRect(handle, out rect)) return null;
        var bounds = Drawing.Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        bounds.Intersect(Forms.SystemInformation.VirtualScreen);
        return bounds.Width > 1 && bounds.Height > 1 ? bounds : null;
    }

    private static bool IsCloaked(IntPtr handle) => DwmGetWindowAttributeInt(handle, 14, out var cloak, sizeof(int)) == 0 && cloak != 0;

    internal static BitmapSource Capture(Drawing.Rectangle bounds, IReadOnlyList<Drawing.Rectangle>? displays = null)
    {
        displays ??= Forms.Screen.AllScreens.Select(screen => screen.Bounds).ToArray();
        using var bitmap = new Drawing.Bitmap(bounds.Width, bounds.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.Clear(Drawing.Color.Black);
            foreach (var display in displays)
            {
                var visible = Drawing.Rectangle.Intersect(bounds, display);
                if (visible.Width <= 0 || visible.Height <= 0) continue;
                graphics.CopyFromScreen(visible.Location, new Drawing.Point(visible.X - bounds.X, visible.Y - bounds.Y),
                    visible.Size, Drawing.CopyPixelOperation.SourceCopy);
            }
        }
        var handle = bitmap.GetHbitmap();
        try
        {
            var image = Imaging.CreateBitmapSourceFromHBitmap(handle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DeleteObject(handle); }
    }

    internal static BitmapSource Crop(BitmapSource desktop, Drawing.Rectangle desktopBounds, Drawing.Rectangle selection)
    {
        var crop = new CroppedBitmap(desktop, new Int32Rect(selection.X - desktopBounds.X, selection.Y - desktopBounds.Y,
            selection.Width, selection.Height));
        crop.Freeze();
        return crop;
    }

    internal static void Place(Window window, Drawing.Rectangle rectangle)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        SetWindowPos(handle, IntPtr.Zero, rectangle.X, rectangle.Y, rectangle.Width, rectangle.Height, 0x0014);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumWindowsCallback(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsCallback callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out NativeRect value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetWindowAttributeInt(IntPtr window, int attribute, out int value, int size);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
