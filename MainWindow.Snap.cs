using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;

namespace EnigmaControl;

public partial class MainWindow
{
    private const int SnapPhotoHotkey = 44, SnapRecordHotkey = 45, SnapReplayHotkey = 46, SnapMarkerHotkey = 47, SnapClipboardHotkey = 48;
    private static readonly string CaptureIndex = Path.Combine(LocalWorkspace.Captures, "index.json");
    private readonly DispatcherTimer _captureTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private List<CaptureEntry> _captures = [];
    private CaptureEntry? _snapPreviewEntry;
    private bool _refreshingCaptures;
    private DesktopCapture.Region? _lastRegion;
    private LocalRecorder? _recorder;
    private CaptureEntry? _recordDraft;
    private bool _captureReady, _captureBusy, _replaySaving, _recordStopping, _exitAfterRecording;
    private Window? _snapToast;
    private string? _encoder;
    private bool _syncingOcrLanguage;

    private void InitializeSnap()
    {
        _encoder = LocalRecorder.FindEncoder();
        LocalRecorder.CleanOldReplayBuffers();
        _captures = LocalWorkspace.Load<List<CaptureEntry>>(CaptureIndex, []).Where(CaptureFileExists).ToList();
        try
        {
            if (Directory.Exists(LocalWorkspace.Captures))
            {
                var known = _captures.Select(item => item.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var path in Directory.EnumerateFiles(LocalWorkspace.Captures).Where(path => IsCaptureExtension(Path.GetExtension(path))))
                {
                    var file = Path.GetFileName(path);
                    if (known.Add(file)) _captures.Add(new CaptureEntry { File = file, Created = File.GetLastWriteTime(path), Source = "Snap" });
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SnapMessage.Text = T("LocalSaveError"); }

        RefreshSnapChoices();
        RefreshOcrLanguage();
        SetAudioInputChoices([]);
        _captureTimer.Tick += async (_, _) => await CaptureTimerTickAsync();
        _captureReady = true;
        RefreshRecordingOptions();
        RefreshCaptures();
        RefreshRecorderUi();
    }

    private void RefreshSnapChoices()
    {
        var tool = (SnapTool.SelectedItem as Choice)?.Value;
        SnapMode.ItemsSource = new[] { new Choice("Area", T("CaptureArea")), new Choice("AllDisplays", T("CaptureAllDisplays")),
            new Choice("Monitor", T("CaptureMonitor")), new Choice("Window", T("CaptureWindow")) };
        SnapMode.SelectedItem = SnapMode.Items.Cast<Choice>().FirstOrDefault(item => item.Value == _preferences.SnapMode) ?? SnapMode.Items[0];
        SnapTool.ItemsSource = new[] { new Choice("Arrow", T("SnapArrow")), new Choice("Box", T("SnapBox")),
            new Choice("Number", T("SnapNumber")), new Choice("Redact", T("SnapRedact")), new Choice("Crop", T("SnapCrop")) };
        SnapTool.SelectedItem = SnapTool.Items.Cast<Choice>().FirstOrDefault(item => item.Value == tool) ?? SnapTool.Items[0];
        RefreshCaptureTargets();
        RefreshRecorderUi();
    }

    private static bool IsCaptureExtension(string extension) => extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase);
    private static bool CaptureFileExists(CaptureEntry entry) =>
        entry is not null && !string.IsNullOrWhiteSpace(entry.File) && Path.GetFileName(entry.File) == entry.File &&
        IsCaptureExtension(Path.GetExtension(entry.File)) && File.Exists(entry.FullPath);

    private void CloseSnap(IntPtr hwnd)
    {
        foreach (var id in new[] { SnapPhotoHotkey, SnapRecordHotkey, SnapReplayHotkey, SnapMarkerHotkey, SnapClipboardHotkey })
            UnregisterHotKey(hwnd, id);
        _captureTimer.Stop();
        CloseRecordHud();
        _snapToast?.Close();
        _recorder?.Dispose();
        _recorder = null;
    }

    private void RefreshCaptureTargets()
    {
        var selected = SnapTarget.SelectedItem;
        if (SnapMode.SelectedItem is Choice { Value: "Window" })
        {
            var windows = DesktopCapture.Windows();
            SnapTarget.ItemsSource = windows;
            SnapTarget.SelectedItem = windows.FirstOrDefault(item => item.Handle == (selected as DesktopCapture.Target)?.Handle) ?? windows.FirstOrDefault();
            SnapTarget.Visibility = Visibility.Visible;
        }
        else if (SnapMode.SelectedItem is Choice { Value: "Monitor" })
        {
            var screens = Forms.Screen.AllScreens.Select((screen, index) => new MonitorChoice(
                $"{T("Screen")} {index + 1} · {screen.Bounds.Width} × {screen.Bounds.Height}", screen.DeviceName)).ToArray();
            var device = (selected as MonitorChoice)?.Device ?? Forms.Screen.FromPoint(Forms.Cursor.Position).DeviceName;
            SnapTarget.ItemsSource = screens;
            SnapTarget.SelectedItem = screens.FirstOrDefault(screen => screen.Device == device) ?? screens.FirstOrDefault();
            SnapTarget.Visibility = Visibility.Visible;
        }
        else
        {
            SnapTarget.ItemsSource = null;
            SnapTarget.Visibility = Visibility.Collapsed;
        }
    }

    private sealed record MonitorChoice(string Label, string Device);

    private void SnapMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_captureReady) return;
        if (SnapMode.SelectedItem is Choice mode) { _preferences.SnapMode = mode.Value; TrySavePreferences(); }
        RefreshCaptureTargets();
    }

    private void RefreshTargets_Click(object sender, RoutedEventArgs e) => RefreshCaptureTargets();

    private async Task<DesktopCapture.Region?> SelectCaptureRegionAsync(string mode, IntPtr target, bool repeat, bool freezeSelection = false,
        string? captureDestination = null, object? targetChoice = null)
    {
        if (repeat && _lastRegion is { } last && Forms.SystemInformation.VirtualScreen.Contains(last.Bounds)) return last;
        if (!freezeSelection && mode == "Window")
        {
            if (target == IntPtr.Zero || DesktopCapture.ProcessName(target) == "EnigmaControl")
                target = ((targetChoice ?? SnapTarget.SelectedItem) as DesktopCapture.Target)?.Handle ?? IntPtr.Zero;
            if (DesktopCapture.GetBounds(target) is not { } window) return null;
            DesktopCapture.SetForegroundWindow(target);
            await Task.Delay(100);
            if (DesktopCapture.GetForegroundWindow() != target) return null;
            return new DesktopCapture.Region(window, DesktopCapture.ProcessName(target));
        }
        if (!freezeSelection && mode == "Monitor")
        {
            var screens = Forms.Screen.AllScreens;
            var screen = target == IntPtr.Zero && (targetChoice ?? SnapTarget.SelectedItem) is MonitorChoice selected
                ? screens.FirstOrDefault(display => display.DeviceName == selected.Device) ?? Forms.Screen.FromPoint(Forms.Cursor.Position)
                : Forms.Screen.FromPoint(Forms.Cursor.Position);
            return new DesktopCapture.Region(screen.Bounds, screen.DeviceName);
        }
        var displays = Forms.Screen.AllScreens.Select(display => display.Bounds).ToArray();
        if (displays.Length == 0) return null;
        var desktopBounds = displays.Aggregate(Drawing.Rectangle.Union);
        if (!freezeSelection && mode == "AllDisplays") return new DesktopCapture.Region(desktopBounds, T("CaptureAllDisplays"));

        var initialMode = mode switch
        {
            "Window" => ScreenRegionPicker.Mode.Window,
            "Monitor" => ScreenRegionPicker.Mode.Monitor,
            "AllDisplays" => ScreenRegionPicker.Mode.AllDisplays,
            _ => ScreenRegionPicker.Mode.Area
        };
        Drawing.Rectangle? initialTarget = initialMode switch
        {
            ScreenRegionPicker.Mode.Window => DesktopCapture.GetBounds(target != IntPtr.Zero && DesktopCapture.ProcessName(target) != "EnigmaControl"
                ? target : (SnapTarget.SelectedItem as DesktopCapture.Target)?.Handle ?? IntPtr.Zero),
            ScreenRegionPicker.Mode.Monitor when target == IntPtr.Zero && SnapTarget.SelectedItem is MonitorChoice selected =>
                Forms.Screen.AllScreens.FirstOrDefault(display => display.DeviceName == selected.Device)?.Bounds,
            _ => null
        };

        var windows = freezeSelection ? DesktopCapture.Windows().Select(item => DesktopCapture.GetBounds(item.Handle))
            .OfType<Drawing.Rectangle>().ToArray() : null;
        var desktop = DesktopCapture.Capture(desktopBounds, displays);
        var selection = await ScreenRegionPicker.PickAsync(desktop, desktopBounds, displays, T("SnapAreaHint"),
            (System.Windows.Media.Brush)FindResource("AccentBrush"), (System.Windows.Media.FontFamily)FindResource("UiFont"),
            windows, freezeSelection ? captureDestination : null, initialMode, initialTarget);
        return selection is { } bounds ? new DesktopCapture.Region(bounds, DesktopCapture.ProcessName(target),
            freezeSelection ? DesktopCapture.Crop(desktop, desktopBounds, bounds) : null) : null;
    }

    private enum SnapOutput { History, Clipboard, Pin, Text }

    private async Task TakeSnapshotAsync(IntPtr target, bool repeat = false, bool fromHotkey = false, SnapOutput output = SnapOutput.History)
    {
        if (_captureBusy) return;
        _captureBusy = true;
        var reopen = IsVisible;
        var restoreOverlay = SuspendOverlays();
        _snapToast?.Close();
        if (reopen) Hide();
        try
        {
            await Task.Delay(125);
            var mode = output != SnapOutput.History ? "Area" : fromHotkey ? _preferences.SnapMode : (SnapMode.SelectedItem as Choice)?.Value ?? "Area";
            if (fromHotkey && _preferences.SnapHotkeyClipboardOnly) output = SnapOutput.Clipboard;
            var region = await SelectCaptureRegionAsync(mode, target, repeat, freezeSelection: true,
                captureDestination: T(output switch
                {
                    SnapOutput.Pin => "PinSnapshot", SnapOutput.Clipboard => "PickerToClipboard",
                    SnapOutput.Text => "ScreenOcr", _ => "PickerToHistory"
                }));
            if (region is null || _allowClose) return;
            var bitmap = region.FrozenImage ?? DesktopCapture.Capture(region.Bounds);
            if (output == SnapOutput.Pin) { PinSnapshot(bitmap); return; }
            if (output == SnapOutput.Text) { await CopyScreenTextAsync(bitmap, reopen); return; }
            if (output == SnapOutput.Clipboard)
            {
                await CopyPrivateScreenshotAsync(bitmap);
                return;
            }
            var capture = NewCapture(".png", region.Source);
            await Task.Run(() => LocalWorkspace.Write(capture.FullPath, LocalWorkspace.Png(bitmap)));
            if (_allowClose) return;
            _lastRegion = region with { FrozenImage = null };
            RegisterCapture(capture);
            if (fromHotkey && !reopen) ShowSnapToast(capture, bitmap);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException)
        { SnapError(T("SnapFailed")); }
        finally
        {
            _captureBusy = false;
            if (reopen && !_allowClose) { Show(); if (output != SnapOutput.Pin) Activate(); if (output == SnapOutput.History) Navigate(SnapPage, NavSnap); }
            restoreOverlay();
        }
    }

    private async Task CopyPrivateScreenshotAsync(BitmapSource bitmap)
    {
        var data = new DataObject();
        data.SetImage(bitmap);
        if (!await TryCopyPrivateAsync(data)) return;
        SnapMessage.Text = T("QuickCopied");
        if (!IsVisible || !SnapPage.IsVisible) _tray.ShowBalloonTip(2500, "Enigma Snap", SnapMessage.Text, Forms.ToolTipIcon.Info);
    }

    private async Task<bool> TryCopyPrivateAsync(DataObject data)
    {
        using var marker = new MemoryStream(new byte[] { 1 });
        data.SetData(PrivateClipMarker, marker, false);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (_allowClose) return false;
            try
            {
                marker.Position = 0;
                System.Windows.Clipboard.SetDataObject(data, true);
                return true;
            }
            catch (ExternalException) { if (attempt < 3) await Task.Delay(45); }
        }
        SnapError(T("ClipboardBusy"));
        return false;
    }

    private async Task CopyScreenTextAsync(BitmapSource bitmap, bool mainWasVisible)
    {
        try
        {
            var png = await Task.Run(() => LocalWorkspace.Png(bitmap));
            var text = await RecognizeImageAsync(null, png);
            if (_allowClose) return;
            if (text.Length == 0) { SnapError(T("NoOcrText")); return; }
            if (!await TryCopyPrivateAsync(new DataObject(DataFormats.UnicodeText, text))) return;
            SnapMessage.Text = T("ScreenOcrCopied");
            if (!mainWasVisible || SnapPage.Visibility != Visibility.Visible)
                _tray.ShowBalloonTip(2400, "Enigma Snap", SnapMessage.Text, Forms.ToolTipIcon.Info);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        { SnapError(T("OcrUnavailable"), error.Message); }
    }

    private CaptureEntry NewCapture(string extension, string source)
    {
        Directory.CreateDirectory(LocalWorkspace.Captures);
        var suffix = Guid.NewGuid().ToString("N")[..8];
        return new CaptureEntry { File = $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss-fff}_{suffix}{extension}", Source = source };
    }

    private void ShowSnapToast(CaptureEntry capture, BitmapSource bitmap)
    {
        _snapToast?.Close();
        var preview = new System.Windows.Controls.Image { Source = bitmap, Width = 185, Height = 100, Stretch = Stretch.Uniform, Margin = new Thickness(0, 0, 0, 7) };
        var copy = new System.Windows.Controls.Button { Content = T("ClipCopy"), Margin = new Thickness(0, 0, 6, 0) };
        var edit = new System.Windows.Controls.Button { Content = T("SnapEdit") };
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Children = { copy, edit } };
        var toast = new Window { Title = "Enigma Snap", Width = 218, Height = 162, Topmost = true, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            Background = (System.Windows.Media.Brush)FindResource("PanelBrush"), Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            Content = new StackPanel { Margin = new Thickness(10), Children = { preview, actions } } };
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        toast.SourceInitialized += (_, _) => DesktopCapture.Place(toast, new Drawing.Rectangle(area.Right - 230, area.Bottom - 177, 218, 162));
        timer.Tick += (_, _) => toast.Close();
        toast.Closed += (_, _) => { timer.Stop(); if (ReferenceEquals(_snapToast, toast)) _snapToast = null; };
        copy.Click += (_, _) => { CopySnapshot(capture, bitmap); toast.Close(); };
        edit.Click += (_, _) => { toast.Close(); ShowFromTray(); Navigate(SnapPage, NavSnap); SnapList.SelectedItem = capture; };
        _snapToast = toast;
        toast.Show();
        timer.Start();
    }

    private async void SnapPicture_Click(object sender, RoutedEventArgs e) => await TakeSnapshotAsync(IntPtr.Zero);
    private async void SnapClipboard_Click(object sender, RoutedEventArgs e) => await TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Clipboard);
    private async void ScreenOcr_Click(object sender, RoutedEventArgs e) => await TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Text);

    private void RefreshOcrLanguage()
    {
        _syncingOcrLanguage = true;
        try
        {
            var choices = new[] { new Choice("", T("OcrAuto")), new Choice("ru", "Русский"), new Choice("en", "English"),
                new Choice("es", "Español"), new Choice("de", "Deutsch"), new Choice("fr", "Français") };
            OcrLanguagePicker.ItemsSource = choices;
            OcrLanguagePicker.SelectedItem = choices.FirstOrDefault(choice => choice.Value == _preferences.OcrLanguage) ?? choices[0];
        }
        finally { _syncingOcrLanguage = false; }
    }

    private void OcrLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingOcrLanguage || !_captureReady || OcrLanguagePicker.SelectedItem is not Choice choice) return;
        _preferences.OcrLanguage = choice.Value;
        TrySavePreferences();
    }
    private async void SnapRepeat_Click(object sender, RoutedEventArgs e) => await TakeSnapshotAsync(IntPtr.Zero, repeat: true);

    private void RegisterCapture(CaptureEntry capture)
    {
        _captures.Insert(0, capture);
        SaveCaptureIndex();
        RefreshCaptures();
        SnapList.SelectedItem = capture;
    }

    private void SaveCaptureIndex()
    {
        try { LocalWorkspace.Write(CaptureIndex, JsonSerializer.SerializeToUtf8Bytes(_captures, LocalWorkspace.Json)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SnapMessage.Text = T("LocalSaveError"); }
    }

    private void RefreshCaptures()
    {
        if (!_captureReady) return;
        var selected = SnapList.SelectedItem as CaptureEntry;
        var query = SnapSearch.Text.Trim();
        var matches = _captures.Where(entry => $"{entry.Caption} {entry.Source} {entry.Ocr} {entry.Created.LocalDateTime:g}".Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(entry => entry.Created).ToArray();
        _refreshingCaptures = true;
        try
        {
            SnapList.ItemsSource = matches;
            SnapList.SelectedItem = matches.FirstOrDefault(entry => entry == selected) ?? matches.FirstOrDefault();
        }
        finally { _refreshingCaptures = false; }
        SnapHistoryEmpty.Text = T(query.Length == 0 ? "SnapEmptyHistory" : "EmptySearch");
        SnapHistoryEmpty.Visibility = SnapList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSnapPreview();
    }

    private void SnapSearch_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => RefreshCaptures();

    private void SnapSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingCaptures) UpdateSnapPreview();
    }

    private void UpdateSnapPreview()
    {
        if (!_captureReady || !SnapPage.IsVisible) return;
        var capture = SnapList.SelectedItem as CaptureEntry;
        if (capture is not null && ReferenceEquals(capture, _snapPreviewEntry)) return;
        _snapPreviewEntry = null;
        SnapPlayer.Stop();
        SnapPlayer.Source = null;
        SnapPreviewEmpty.Visibility = capture is null ? Visibility.Visible : Visibility.Collapsed;
        SnapFileActions.Visibility = capture is null ? Visibility.Collapsed : Visibility.Visible;
        SnapEditor.SetImage(null);
        SnapImageTools.Visibility = capture is { IsVideo: false } ? Visibility.Visible : Visibility.Collapsed;
        SnapEditor.Visibility = SnapImageTools.Visibility;
        SnapVideoTools.Visibility = capture is { IsVideo: true } ? Visibility.Visible : Visibility.Collapsed;
        SnapPlayer.Visibility = SnapVideoTools.Visibility;
        SnapReport.IsEnabled = SnapExport.IsEnabled = capture is not null;
        SnapOpenFile.IsEnabled = SnapCopyPath.IsEnabled = SnapDelete.IsEnabled = capture is not null;
        SnapMarkerList.ItemsSource = null;
        if (capture is null) return;
        try
        {
            if (capture.IsVideo)
            {
                SnapPlayer.Source = new Uri(capture.FullPath);
                SnapMarkerList.ItemsSource = capture.Markers.Select(marker => new Choice(marker.ToString(CultureInfo.InvariantCulture),
                    TimeSpan.FromSeconds(marker).ToString(@"mm\:ss\.f"))).ToArray();
                TrimFrom.Text = "0";
                TrimTo.Text = "";
            }
            else SnapEditor.SetImage(LocalWorkspace.Image(capture.FullPath));
            _snapPreviewEntry = capture;
            if (SnapPage.IsVisible) AnimatePage(capture.IsVideo ? SnapPlayer : SnapEditor);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException)
        { SnapMessage.Text = T("SnapFailed"); }
    }

    private void SnapTool_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (SnapTool.SelectedItem is Choice tool && SnapEditor is not null) SnapEditor.Tool = tool.Value;
    }
    private void SnapUndo_Click(object sender, RoutedEventArgs e) => SnapEditor.Undo();

    private void CopySnapshot(CaptureEntry capture, BitmapSource bitmap)
    {
        try
        {
            var data = new DataObject();
            data.SetImage(bitmap);
            PutClipboard(data);
            if (_preferences.ClipEnabled)
            {
                var bytes = LocalWorkspace.Png(bitmap);
                if (bytes.Length <= 4_000_000)
                    AddClip(new ClipEntry { Kind = "Image", Png = bytes, Fingerprint = Hash(bytes), CaptureFile = capture.File, Source = "Enigma Snap" });
            }
            SnapMessage.Text = T("ClipCopied");
        }
        catch (Exception error) when (error is ExternalException or IOException or NotSupportedException) { SnapMessage.Text = T("ClipboardBusy"); }
    }

    private void SnapCopy_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is CaptureEntry { IsVideo: false } capture && SnapEditor.RenderImage() is { } image)
            CopySnapshot(capture, image);
    }

    private void SnapSaveEdits_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is not CaptureEntry { IsVideo: false } original || SnapEditor.RenderImage() is not { } image) return;
        try
        {
            var edited = NewCapture(".png", original.Source);
            LocalWorkspace.Write(edited.FullPath, LocalWorkspace.Png(image));
            RegisterCapture(edited);
            SnapMessage.Text = T("SnapSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SnapError(T("LocalSaveError")); }
    }

    private void SnapFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(LocalWorkspace.Captures); OpenSettings(LocalWorkspace.Captures); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { SnapError(T("LocalSaveError")); }
    }

    private void SnapOpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is CaptureEntry capture && CaptureFileExists(capture)) OpenSettings(capture.FullPath);
    }

    private void SnapCopyPath_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is not CaptureEntry capture || !CaptureFileExists(capture)) return;
        try
        {
            PutClipboard(new DataObject(DataFormats.UnicodeText, capture.FullPath));
            if (_preferences.ClipEnabled)
                AddClip(new ClipEntry { Text = capture.FullPath, CaptureFile = capture.File,
                    Source = "Enigma Snap", Fingerprint = Hash(Encoding.UTF8.GetBytes(capture.FullPath)) });
            SnapMessage.Text = T("ClipCopied");
        }
        catch (ExternalException) { SnapMessage.Text = T("ClipboardBusy"); }
    }

    private void SnapDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is not CaptureEntry capture ||
            System.Windows.MessageBox.Show(this, T("SnapDeleteConfirm"), "Enigma Snap",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        SnapPlayer.Close();
        SnapPlayer.Source = null;
        try { File.Delete(capture.FullPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SnapError(T("LocalSaveError"));
            return;
        }
        _captures.Remove(capture);
        foreach (var entry in _clips.Where(entry => entry.CaptureFile == capture.File)) entry.CaptureFile = null;
        UpdateClipStore();
        SaveCaptureIndex();
        RefreshCaptures();
        SnapMessage.Text = T("Deleted");
    }

    private void SnapExport_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is not CaptureEntry capture) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = capture.Caption, Filter = capture.IsVideo ? "MP4 (*.mp4)|*.mp4" : "PNG (*.png)|*.png"
        };
        if (dialog.ShowDialog(this) != true) return;
        if (string.Equals(capture.FullPath, dialog.FileName, StringComparison.OrdinalIgnoreCase)) { SnapMessage.Text = T("SnapUseCopy"); return; }
        try
        {
            if (capture.IsVideo) File.Copy(capture.FullPath, dialog.FileName, overwrite: true);
            else if (SnapEditor.RenderImage() is { } image) LocalWorkspace.Write(dialog.FileName, LocalWorkspace.Png(image));
            SnapMessage.Text = T("SnapSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SnapError(T("LocalSaveError")); }
    }

    private void SnapPlay_Click(object sender, RoutedEventArgs e)
    {
        if (SnapPlayer.Source is not null) SnapPlayer.Play();
    }
    private void SnapPause_Click(object sender, RoutedEventArgs e) => SnapPlayer.Pause();
    private void SnapMarkerSeek_Click(object sender, RoutedEventArgs e)
    {
        if (SnapMarkerList.SelectedItem is Choice marker && double.TryParse(marker.Value, CultureInfo.InvariantCulture, out var seconds))
            SnapPlayer.Position = TimeSpan.FromSeconds(seconds);
    }

    private async void SnapTrim_Click(object sender, RoutedEventArgs e)
    {
        if (_encoder is null || SnapList.SelectedItem is not CaptureEntry { IsVideo: true } source || _captureBusy) return;
        if (!TrySeconds(TrimFrom.Text, out var start) || !TrySeconds(TrimTo.Text, out var end) || start < 0 || end <= start || end > 86400)
        { SnapMessage.Text = T("SnapTrimInvalid"); return; }
        var trimmed = NewCapture(".mp4", source.Source);
        _captureBusy = true;
        try
        {
            await LocalRecorder.TrimAsync(_encoder, source.FullPath, trimmed.FullPath, start, end - start);
            trimmed.Markers = source.Markers.Where(marker => marker >= start && marker < end).Select(marker => marker - start).ToList();
            RegisterCapture(trimmed);
            SnapMessage.Text = T("SnapSaved");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { SnapError(T("SnapFailed"), error.Message); }
        finally { _captureBusy = false; }
    }

    private static bool TrySeconds(string text, out double seconds) =>
        (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out seconds) ||
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)) && double.IsFinite(seconds);

    private async void SnapReadText_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is not CaptureEntry { IsVideo: false } capture || SnapEditor.RenderImage() is not { } current) return;
        var folder = Path.Combine(LocalWorkspace.Root, "Scratch");
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
        SnapReadText.IsEnabled = false;
        var edited = SnapEditor.HasEdits;
        try
        {
            if (edited)
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllBytesAsync(temporary, LocalWorkspace.Png(current));
            }
            var result = await RecognizeImageAsync(edited ? temporary : capture.FullPath);
            // Index only the stored file. Text from unsaved edits can still be copied.
            if (!edited)
            {
                capture.Ocr = result;
                SaveCaptureIndex();
            }
            if (result.Length > 0) PutClipboard(new DataObject(DataFormats.UnicodeText, result));
            SnapMessage.Text = T(result.Length == 0 ? "NoOcrText" : "ClipCopied");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
        { SnapMessage.Text = T("OcrUnavailable"); }
        finally { SnapReadText.IsEnabled = true; try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private Task<string> RecognizeImageAsync(string? path, byte[]? png = null) => RunOcrAsync(path, png, _preferences.OcrLanguage);

    private static async Task<string> RunOcrAsync(string? path, byte[]? png, string? language)
    {
        using var source = typeof(MainWindow).Assembly.GetManifestResourceStream("EnigmaControl.ReadImageText")
            ?? throw new InvalidOperationException();
        using var reader = new StreamReader(source, Encoding.UTF8);
        var script = await reader.ReadToEndAsync();
        var powershell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var options = new ProcessStartInfo(powershell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, RedirectStandardInput = png is not null, StandardOutputEncoding = Encoding.UTF8 };
        if (path is null) options.Environment.Remove("ENIGMA_SNAP_OCR_IMAGE");
        else options.Environment["ENIGMA_SNAP_OCR_IMAGE"] = path;
        if (string.IsNullOrEmpty(language)) options.Environment.Remove("ENIGMA_SNAP_OCR_LANGUAGE");
        else options.Environment["ENIGMA_SNAP_OCR_LANGUAGE"] = language;
        if (png is not null) options.StandardInputEncoding = new UTF8Encoding(false);
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script })
            options.ArgumentList.Add(arg);
        using var process = Process.Start(options) ?? throw new InvalidOperationException();
        var text = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
        try
        {
            if (png is not null)
            {
                try { await process.StandardInput.BaseStream.WriteAsync(png, timeout.Token); }
                finally { process.StandardInput.Close(); }
            }
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw new InvalidOperationException(); }
        if (process.ExitCode != 0) throw new InvalidOperationException(await errors);
        return (await text).Trim();
    }

    private void SnapError(string message, string? details = null)
    {
        if (_allowClose) return;
        SnapMessage.Text = message;
        SnapMessage.ToolTip = details;
        RecordMessage.Text = message;
        RecordMessage.ToolTip = details;
        if (!IsVisible) _tray.ShowBalloonTip(3400, "Enigma Snap", message, Forms.ToolTipIcon.Warning);
    }
}
