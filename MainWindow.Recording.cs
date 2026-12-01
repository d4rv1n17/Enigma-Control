using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;

namespace EnigmaControl;

public partial class MainWindow
{
    private Window? _recordHud;
    private string[] _recordingDevices = [];
    private bool _syncingRecordAudio;
    private TextBlock? _recordHudLabel;

    private void ShowRecordHud(Drawing.Rectangle recording, bool replay)
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var placement = new Drawing.Rectangle(area.Right - 370, area.Top + 18, 354, 86);
        var label = new TextBlock { Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"), FontWeight = FontWeights.SemiBold };
        var stop = new System.Windows.Controls.Button { Content = T("SnapStop"), Margin = new Thickness(0, 0, 7, 0), Padding = new Thickness(9, 4, 9, 4) };
        var action = new System.Windows.Controls.Button { Content = T(replay ? "SnapSaveReplay" : "SnapMarker"), Padding = new Thickness(9, 4, 9, 4) };
        var actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 0), Children = { stop, action } };
        var window = new Window
        {
            Title = "Enigma Snap", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Topmost = true, ShowActivated = false, Width = 354, Height = 86,
            Background = (System.Windows.Media.Brush)FindResource("PanelBrush"), Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            Content = new StackPanel { Margin = new Thickness(12), Children = { label, actions } }
        };
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (placement.IntersectsWith(recording) &&
            (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) || !SetWindowDisplayAffinity(hwnd, 0x11)))
        {
            window.Close();
            return;
        }
        DesktopCapture.Place(window, placement);
        stop.Click += async (_, _) => await StopRecordingAsync();
        action.Click += async (_, _) => { if (replay) await SaveReplayAsync(); else MarkRecording(); };
        _recordHud = window;
        _recordHudLabel = label;
        window.Show();
        RefreshRecorderUi();
    }

    private void CloseRecordHud()
    {
        _recordHud?.Close();
        _recordHud = null;
        _recordHudLabel = null;
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);

    private void SetAudioInputChoices(string[] devices)
    {
        _recordingDevices = devices;
        var choices = new[] { new Choice("", T("Off")) }.Concat(devices.Select(device => new Choice(device, device))).ToArray();
        var systemChoices = choices.Take(1).Append(new Choice(SystemAudioPipe.Selector, T("SnapDefaultOutput"))).Concat(choices.Skip(1)).ToArray();
        _syncingRecordAudio = true;
        try
        {
            SnapMicrophone.ItemsSource = choices;
            SnapSystemAudio.ItemsSource = systemChoices;
            // Keep a saved choice visible until a refresh can verify its availability.
            RestoreAudioChoice(SnapMicrophone, choices, _preferences.SnapMicrophone);
            RestoreAudioChoice(SnapSystemAudio, systemChoices, _preferences.SnapSystemAudio);
        }
        finally { _syncingRecordAudio = false; }
    }

    private void RecordingAudio_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncingRecordAudio || !_captureReady) return;
        _preferences.SnapMicrophone = (SnapMicrophone.SelectedItem as Choice)?.Value;
        _preferences.SnapSystemAudio = (SnapSystemAudio.SelectedItem as Choice)?.Value;
        TrySavePreferences();
    }

    private static void RestoreAudioChoice(System.Windows.Controls.ComboBox combo, Choice[] choices, string? selected)
    {
        if (!string.IsNullOrEmpty(selected) && !choices.Any(choice => choice.Value == selected))
        {
            var choice = new Choice(selected, selected);
            combo.ItemsSource = choices.Append(choice).ToArray();
            combo.SelectedItem = choice;
        }
        else combo.SelectedItem = choices.FirstOrDefault(choice => choice.Value == selected) ?? choices[0];
    }

    private async void SnapRefreshAudio_Click(object sender, RoutedEventArgs e)
    {
        RefreshAudioInputs.IsEnabled = false;
        try
        {
            _encoder = LocalRecorder.FindEncoder();
            if (_encoder is null) { SnapError(T("SnapEncoderMissing")); return; }
            var devices = await LocalRecorder.GetInputsAsync(_encoder);
            SetAudioInputChoices(devices);
            SnapMessage.Text = $"{T("SnapInputs")} · {devices.Length}";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { SnapError(T("SnapFailed"), ex.Message); }
        finally { RefreshAudioInputs.IsEnabled = true; }
    }

    private async void SnapRecord_Click(object sender, RoutedEventArgs e) => await ToggleRecordingAsync(IntPtr.Zero);
    private async void SnapBuffer_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder is { Replay: true }) await StopRecordingAsync();
        else if (_recorder is null) await StartRecordingAsync(IntPtr.Zero, replay: true);
    }

    private async void SnapSaveReplay_Click(object sender, RoutedEventArgs e) => await SaveReplayAsync();
    private void SnapAddMarker_Click(object sender, RoutedEventArgs e) => MarkRecording();

    private async Task ToggleRecordingAsync(IntPtr target)
    {
        if (_recorder is not null) await StopRecordingAsync();
        else await StartRecordingAsync(target, replay: false);
    }

    private async Task StartRecordingAsync(IntPtr target, bool replay)
    {
        if (_captureBusy || _recorder is not null || _recordStopping) return;
        _encoder = LocalRecorder.FindEncoder();
        if (_encoder is null) { SnapError(T("SnapEncoderMissing")); return; }
        _captureBusy = true;
        var resumeOverlays = SuspendOverlays();
        var reopen = IsVisible;
        if (reopen) Hide();
        _snapToast?.Close();
        try
        {
            await Task.Delay(135);
            var source = _preferences.RecordingSource ?? _preferences.SnapMode;
            var region = await SelectCaptureRegionAsync(source, target, repeat: false, targetChoice: RecordTarget.SelectedItem);
            if (region is null)
            {
                if (source == "Window") SnapError(T("SnapNoTarget"));
                return;
            }

            _preferences.SnapMicrophone = (SnapMicrophone.SelectedItem as Choice)?.Value;
            _preferences.SnapSystemAudio = (SnapSystemAudio.SelectedItem as Choice)?.Value;
            TrySavePreferences();
            var draft = NewCapture(".mp4", region.Source);
            await Task.Delay(100);
            if (_allowClose) return;
            _recorder = await LocalRecorder.StartAsync(_encoder, region.Bounds, draft.FullPath, replay,
                [_preferences.SnapMicrophone, _preferences.SnapSystemAudio], _preferences.Recording);
            _recordDraft = draft;
            _resumeRecordingOverlays = resumeOverlays;
            _lastRegion = region;
            _captureTimer.Start();
            RefreshRecorderUi();
            RebuildTrayMenu();
            ShowRecordHud(region.Bounds, replay);
            var shortcut = ToolkitShortcut(SnapRecordHotkey);
            var message = T(replay ? "SnapBufferActive" : "SnapRecording");
            _tray.ShowBalloonTip(2300, "Enigma Snap", shortcut.Length > 0 ? $"{message} · {shortcut}" : message, Forms.ToolTipIcon.Info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        { SnapError(T("SnapFailed"), ex.Message); }
        finally
        {
            _captureBusy = false;
            RefreshRecorderUi();
            if (_recorder is null && reopen && !_allowClose) { Show(); Activate(); }
            resumeOverlays();
        }
    }

    private void MarkRecording()
    {
        if (_recorder is not { Replay: false } recorder || _recordDraft is not { } draft || _recordStopping) return;
        // Keep markers at least a quarter-second apart.
        var seconds = recorder.Elapsed.TotalSeconds;
        if (draft.Markers.Count == 0 || seconds - draft.Markers[^1] >= .25)
            draft.Markers.Add(seconds);
        if (!IsVisible) _tray.ShowBalloonTip(1100, "Enigma Snap", $"{T("SnapMarker")} · {recorder.Elapsed:mm\\:ss}", Forms.ToolTipIcon.Info);
        RefreshRecorderUi();
    }

    private async Task CaptureTimerTickAsync()
    {
        if (_recorder is not { } recorder || _recordStopping) return;
        if (recorder.Exited && !_replaySaving)
        {
            await StopRecordingAsync();
            return;
        }
        if (recorder.Replay && !_replaySaving) recorder.PruneReplay();
        RefreshRecorderUi();
    }

    private void RefreshRecorderUi()
    {
        if (!_captureReady) return;
        var recorder = _recorder;
        var active = recorder is not null;
        var replay = recorder?.Replay == true;
        SnapRecord.Content = T(active ? "SnapStop" : "SnapRecord");
        SnapBuffer.Content = T(replay ? "SnapStopBuffer" : "SnapBuffer");
        SnapBuffer.IsEnabled = !active || replay;
        SnapSaveReplay.IsEnabled = replay && !_replaySaving && !_recordStopping;
        SnapAddMarker.IsEnabled = active && !replay && !_recordStopping;
        RecordStart.Content = SnapRecord.Content;
        RecordReplay.Content = SnapBuffer.Content;
        RecordStart.IsEnabled = !_recordStopping && !_replaySaving;
        RecordReplay.IsEnabled = SnapBuffer.IsEnabled && !_recordStopping && !_replaySaving;
        RecordSaveReplay.IsEnabled = SnapSaveReplay.IsEnabled;
        RecordMarker.IsEnabled = SnapAddMarker.IsEnabled;
        RecordSettings.IsEnabled = !active && !_captureBusy;
        var replayLength = string.Format(T("SaveReplayLength"), recorder?.ReplaySeconds ?? _preferences.Recording.ReplaySeconds);
        SnapSaveReplay.Content = RecordSaveReplay.Content = replayLength;
        SnapRecorderState.Text = active ? $"{T(replay ? "SnapBufferActive" : "SnapRecording")} · {recorder!.Elapsed:hh\\:mm\\:ss}"
            : T("SnapRecorderIdle");
        RecordState.Text = SnapRecorderState.Text;
        if (_recordHudLabel is not null)
            _recordHudLabel.Text = $"{SnapRecorderState.Text} · {T("SnapMic")}: {(string.IsNullOrEmpty(_preferences.SnapMicrophone) ? T("Off") : T("On"))}";
    }

    private async Task SaveReplayAsync()
    {
        if (_recorder is not { Replay: true } recorder || _recordStopping || _replaySaving) return;
        _replaySaving = true;
        RefreshRecorderUi();
        CaptureEntry? capture = null;
        try
        {
            capture = NewCapture(".mp4", _recordDraft?.Source ?? "Snap");
            await recorder.SaveReplayAsync(capture.FullPath);
            RegisterCapture(capture);
            SnapMessage.Text = T("SnapSaved");
            if (!IsVisible) _tray.ShowBalloonTip(2100, "Enigma Snap", T("SnapSaved"), Forms.ToolTipIcon.Info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { SnapError(T("SnapReplayNotReady"), e.Message); }
        finally
        {
            _replaySaving = false;
            RefreshRecorderUi();
            if (_exitAfterRecording) await StopRecordingAsync();
        }
    }

    private async Task StopRecordingAsync()
    {
        if (_recorder is not { } recorder || _recordStopping || _replaySaving) return;
        _recordStopping = true;
        _captureTimer.Stop();
        try
        {
            await recorder.StopAsync();
            if (!recorder.Replay && _recordDraft is { } draft && CaptureFileExists(draft) && new FileInfo(draft.FullPath).Length >= 1024)
            {
                RegisterCapture(draft);
                SnapMessage.Text = T("SnapSaved");
                if (!IsVisible && !_exitAfterRecording) _tray.ShowBalloonTip(2300, "Enigma Snap", T("SnapSaved"), Forms.ToolTipIcon.Info);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { SnapError(T("SnapFailed"), ex.Message); }
        finally
        {
            recorder.Dispose();
            CloseRecordHud();
            _recorder = null;
            _resumeRecordingOverlays?.Invoke();
            _resumeRecordingOverlays = null;
            _recordDraft = null;
            _recordStopping = false;
            RefreshRecorderUi();
            if (_exitAfterRecording) Close();
            else RebuildTrayMenu();
        }
    }

    private void SnapReport_Click(object sender, RoutedEventArgs e)
    {
        if (SnapList.SelectedItem is not CaptureEntry capture) return;
        var panel = new StackPanel { Margin = new Thickness(19) };
        panel.Children.Add(new TextBlock { Text = capture.Caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        var keys = new[] { "SnapBugTitle", "SnapBugSteps", "SnapBugExpected", "SnapBugActual" };
        var fields = keys.Select((key, index) =>
        {
            var input = new System.Windows.Controls.TextBox { MinHeight = index == 0 ? 32 : 68, AcceptsReturn = index > 0,
                TextWrapping = TextWrapping.Wrap, MaxLength = 16000, Style = (Style)FindResource("DarkTextBox"), Margin = new Thickness(0, 4, 0, 10) };
            panel.Children.Add(new TextBlock { Text = T(key) });
            panel.Children.Add(input);
            return input;
        }).ToArray();
        string Report() => "# " + fields[0].Text.Trim().Replace("\r", "").Replace("\n", " ") + "\n\n" +
            string.Join("\n\n", keys.Skip(1).Select((key, index) => $"## {T(key)}\n{fields[index + 1].Text.Trim()}")) +
            $"\n\n[{capture.Caption}]({capture.Caption})\n";
        var reportStatus = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        var copy = new System.Windows.Controls.Button { Content = T("SnapCopyReport") };
        var pack = new System.Windows.Controls.Button { Content = T("SnapBundle"), Margin = new Thickness(8, 0, 0, 0) };
        panel.Children.Add(new WrapPanel { Children = { copy, pack } });
        panel.Children.Add(reportStatus);
        var dialog = new Window { Title = T("SnapReport"), Width = 600, Height = 570, Owner = this, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = (System.Windows.Media.Brush)FindResource("PanelBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"), Content = new ScrollViewer { Content = panel } };
        copy.Click += (_, _) =>
        {
            try
            {
                var text = Report();
                PutClipboard(new DataObject(DataFormats.UnicodeText, text));
                if (_preferences.ClipEnabled)
                    AddClip(new ClipEntry { Text = text, Fingerprint = Hash(Encoding.UTF8.GetBytes(text)), Source = "Enigma Snap", CaptureFile = capture.File });
                reportStatus.Text = T("ClipCopied");
            }
            catch (System.Runtime.InteropServices.ExternalException) { reportStatus.Text = T("ClipboardBusy"); }
        };
        pack.Click += (_, _) =>
        {
            var save = new Microsoft.Win32.SaveFileDialog { Filter = "ZIP (*.zip)|*.zip", DefaultExt = ".zip",
                FileName = "enigma-bug-" + Path.GetFileNameWithoutExtension(capture.Caption) + ".zip" };
            if (save.ShowDialog(dialog) != true) return;
            var pending = save.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var archive = ZipFile.Open(pending, ZipArchiveMode.Create))
                {
                    using (var output = new StreamWriter(archive.CreateEntry("report.md").Open(), new UTF8Encoding(false))) output.Write(Report());
                    if (!capture.IsVideo && SnapEditor.RenderImage() is { } image)
                    {
                        using var output = archive.CreateEntry(capture.Caption).Open();
                        output.Write(LocalWorkspace.Png(image));
                    }
                    else archive.CreateEntryFromFile(capture.FullPath, capture.Caption);
                }
                File.Move(pending, save.FileName, overwrite: true);
                reportStatus.Text = T("SnapSaved");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { reportStatus.Text = T("LocalSaveError"); }
            finally { try { File.Delete(pending); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        };
        dialog.Loaded += (_, _) => fields[0].Focus();
        dialog.ShowDialog();
    }
}
