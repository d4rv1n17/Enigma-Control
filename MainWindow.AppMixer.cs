using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace EnigmaControl;

public partial class MainWindow
{
    private WindowsAppMixer.Row[] _mixerRows = [];
    private bool _mixerRefreshing;

    private void OpenAppMixer()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) ShowFromTray();
        Navigate(AudioPage, NavSound);
        JumpToSection(AppMixerHeading);
    }

    private void AppMixerRefresh_Click(object sender, RoutedEventArgs e) => RefreshAppMixer();
    private void WindowsMixer_Click(object sender, RoutedEventArgs e) => OpenSettings("ms-settings:apps-volume");

    private async void RefreshAppMixer()
    {
        if (_mixerRefreshing || !AudioPage.IsVisible || AppMixerRows.IsMouseCaptureWithin) return;
        _mixerRefreshing = true;
        try
        {
            var rows = await Task.Run(WindowsAppMixer.Read);
            if (!AudioPage.IsVisible || _allowClose || AppMixerRows.IsMouseCaptureWithin) return;
            AppMixerEmpty.Text = T(rows is null ? "Unavailable" : "MixerNoApps");
            AppMixerEmpty.Visibility = rows is { Length: > 0 } ? Visibility.Collapsed : Visibility.Visible;
            if (!_mixerRows.SequenceEqual(rows ?? []))
                AppMixerRows.ItemsSource = _mixerRows = rows ?? [];
        }
        finally { _mixerRefreshing = false; }
    }

    private void MixerLevel_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => CommitMixerLevel(sender);

    private void MixerLevel_KeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            CommitMixerLevel(sender);
    }

    private void CommitMixerLevel(object sender)
    {
        if (sender is not Slider { DataContext: WindowsAppMixer.Row row } slider) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (_allowClose) return;
            var percent = (int)Math.Round(slider.Value);
            if (percent == row.Percent) return;
            if (!WindowsAppMixer.Change(row.ProcessId, percent, null))
            {
                slider.SetCurrentValue(Slider.ValueProperty, (double)row.Percent);
                AppMixerStatus.Text = T("Unavailable");
            }
            else AppMixerStatus.Text = "";
            RefreshAppMixer();
        });
    }

    private void MixerMute_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { DataContext: WindowsAppMixer.Row row }) return;
        AppMixerStatus.Text = WindowsAppMixer.Change(row.ProcessId, null, !row.Muted) ? "" : T("Unavailable");
        RefreshAppMixer();
    }
}
