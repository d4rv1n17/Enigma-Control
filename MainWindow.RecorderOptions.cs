using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Forms = System.Windows.Forms;

namespace EnigmaControl;

public partial class MainWindow
{
    private bool _syncingRecordingOptions;

    private void OpenRecorder_Click(object sender, RoutedEventArgs e) => OpenRecorder();

    private void OpenRecorder()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) ShowFromTray();
        Navigate(RecorderPage, NavRecorder);
    }

    private void RefreshRecordingOptions()
    {
        _syncingRecordingOptions = true;
        try
        {
            var options = _preferences.Recording.Normalize();
            SetChoices(RecordSource, SnapMode.Items.Cast<Choice>(), _preferences.RecordingSource ?? _preferences.SnapMode);
            SetChoices(RecordFps, new[] { 24, 30, 48, 60 }.Select(value => new Choice(Number(value), $"{value} FPS")), Number(options.Fps));
            SetChoices(RecordResolution, new[] { new Choice("0", T("RecordNative")) }.Concat(
                new[] { 720, 1080, 1440, 2160 }.Select(value => new Choice(Number(value), $"{value}p"))), Number(options.Height));
            SetChoices(RecordQuality, [new("24", T("RecordStandard")), new("18", T("RecordHigh")), new("29", T("RecordCompact"))], Number(options.Crf));
            SetChoices(RecordSpeed, [new("ultrafast", T("RecordFast")), new("veryfast", T("RecordBalanced")), new("fast", T("RecordEfficient"))], options.Speed);
            SetChoices(RecordDuration, new[] { 30, 15, 60, 120 }.Select(value => new Choice(Number(value), $"{value} s")), Number(options.ReplaySeconds));
            RecordCursor.IsChecked = options.Cursor;
        }
        finally { _syncingRecordingOptions = false; }
        RefreshRecordingTargets();
        RefreshRecorderUi();
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static void SetChoices(System.Windows.Controls.ComboBox box, IEnumerable<Choice> choices, string value)
    {
        var items = choices.ToArray();
        box.ItemsSource = items;
        box.SelectedItem = items.FirstOrDefault(item => item.Value == value) ?? items.FirstOrDefault();
    }

    private void RefreshRecordingTargets()
    {
        var selected = RecordTarget.SelectedItem;
        var mode = (RecordSource.SelectedItem as Choice)?.Value;
        RecordTarget.Visibility = mode is "Window" or "Monitor" ? Visibility.Visible : Visibility.Collapsed;
        if (mode == "Window")
        {
            var windows = DesktopCapture.Windows();
            RecordTarget.ItemsSource = windows;
            RecordTarget.SelectedItem = windows.FirstOrDefault(item => item.Handle == (selected as DesktopCapture.Target)?.Handle) ?? windows.FirstOrDefault();
        }
        else if (mode == "Monitor")
        {
            var screens = Forms.Screen.AllScreens.Select((screen, index) => new MonitorChoice(
                $"{T("Screen")} {index + 1} · {screen.Bounds.Width} × {screen.Bounds.Height}", screen.DeviceName)).ToArray();
            RecordTarget.ItemsSource = screens;
            RecordTarget.SelectedItem = screens.FirstOrDefault(item => item.Device == (selected as MonitorChoice)?.Device) ?? screens.FirstOrDefault();
        }
        else RecordTarget.ItemsSource = null;
    }

    private void RefreshRecordTargets_Click(object sender, RoutedEventArgs e) => RefreshRecordingTargets();

    private void RecordingChoice_Changed(object sender, SelectionChangedEventArgs e) => UpdateRecordingOptions(sender);
    private void RecordingCursor_Changed(object sender, RoutedEventArgs e) => UpdateRecordingOptions(sender);

    private void UpdateRecordingOptions(object sender)
    {
        if (_syncingRecordingOptions || !_captureReady || RecordCursor is null) return;
        string? Read(System.Windows.Controls.ComboBox box) => (box.SelectedItem as Choice)?.Value;
        int Int(System.Windows.Controls.ComboBox box, int fallback) => int.TryParse(Read(box), out var value) ? value : fallback;
        var before = _preferences.Recording;
        _preferences.Recording = new RecordingOptions(Int(RecordFps, before.Fps), Int(RecordResolution, before.Height),
            Int(RecordQuality, before.Crf), Read(RecordSpeed) ?? before.Speed, RecordCursor.IsChecked == true, Int(RecordDuration, before.ReplaySeconds));
        if (ReferenceEquals(sender, RecordSource))
        {
            _preferences.RecordingSource = Read(RecordSource);
            RefreshRecordingTargets();
        }
        TrySavePreferences();
        RefreshRecorderUi();
    }
}
