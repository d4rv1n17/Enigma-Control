using System.Windows;
using System.Windows.Media.Imaging;

namespace EnigmaControl;

public partial class MainWindow
{
    private readonly List<PinnedSnapWindow> _pinnedSnaps = [];

    private void PinSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is CaptureEntry { IsVideo: false } && SnapEditor.RenderImage() is { } image) PinSnapshot(image);
    }

    private async void CapturePin_Click(object sender, RoutedEventArgs e) => await TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Pin);

    private void PinSnapshot(BitmapSource image)
    {
        if (_pinnedSnaps.Count >= 8) { SnapError(T("PinSnapshotLimit")); return; }
        var pin = new PinnedSnapWindow(image);
        if (_pinnedSnaps.LastOrDefault() is { } previous)
        {
            var area = SystemParameters.WorkArea;
            pin.WindowStartupLocation = WindowStartupLocation.Manual;
            pin.Left = Math.Clamp(previous.Left + 24, area.Left, Math.Max(area.Left, area.Right - pin.Width));
            pin.Top = Math.Clamp(previous.Top + 24, area.Top, Math.Max(area.Top, area.Bottom - pin.Height));
        }
        pin.Closed += (_, _) => { _pinnedSnaps.Remove(pin); if (!_allowClose) RebuildTrayMenu(); };
        _pinnedSnaps.Add(pin);
        pin.Show();
        RebuildTrayMenu();
    }

    private void ClosePinnedSnaps()
    {
        foreach (var pin in _pinnedSnaps.ToArray()) pin.Close();
    }
}
