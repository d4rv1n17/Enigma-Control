using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace EnigmaControl;

public partial class PinnedSnapWindow : Window
{
    internal PinnedSnapWindow(BitmapSource image)
    {
        InitializeComponent();
        Picture.Source = image;
        var scale = Math.Min(1, Math.Min(500.0 / image.PixelWidth, 350.0 / image.PixelHeight));
        Width = Math.Clamp(image.PixelWidth * scale + 5, MinWidth, 505);
        Height = Math.Clamp(image.PixelHeight * scale + 40, MinHeight, 390);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void DragHeader(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void HandleKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
