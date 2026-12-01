using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace EnigmaControl;

public partial class MainWindow
{
    private const int OverlayHotkey = 50, ScreenOcrHotkey = 51;
    private readonly List<OverlayWindow> _overlayWindows = [];
    private readonly Dictionary<OverlayWidget, OverlayWindow> _pinnedWidgets = [];
    private readonly DispatcherTimer _widgetTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _overlayPositionTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly HashSet<OverlayWidget> _overlayPositionUpdates = [];
    private OverlayWindow? _overlayPanel;
    private IntPtr _overlayTarget;
    private bool _overlayAudioRefreshing;
    private Action? _resumeRecordingOverlays;

    private void InitializeOverlay()
    {
        _widgetTimer.Tick += (_, _) => RefreshOverlay();
        _overlayPositionTimer.Tick += (_, _) => SaveOverlayPositions();
    }

    private void RestorePinnedWidgets()
    {
        if (_allowClose) return;
        var screens = Forms.Screen.AllScreens;
        foreach (var position in _preferences.OverlayPlacements.DistinctBy(item => item.Widget).ToArray())
        {
            var screen = screens.FirstOrDefault(item => item.DeviceName == position.Display) ?? Forms.Screen.PrimaryScreen;
            if (screen is not null && CreateOverlayWindow(position.Widget, screen, position) is { } window)
                _pinnedWidgets[position.Widget] = window;
        }
    }
    private void Overlay_Click(object sender, RoutedEventArgs e) => ToggleOverlay();

    private void ToggleOverlay()
    {
        if (_captureBusy || _allowClose) return;
        if (_overlayPanel is { } open) { open.Close(); return; }
        var target = DesktopCapture.GetForegroundWindow();
        if (DesktopCapture.ProcessName(target) != "EnigmaControl") _overlayTarget = target;
        _overlayPanel = CreateOverlayWindow(null, Forms.Screen.FromPoint(Forms.Cursor.Position));
        _overlayPanel?.Activate();
    }

    private OverlayWindow? CreateOverlayWindow(OverlayWidget? widget, Forms.Screen screen, OverlayPlacement? position = null)
    {
        var overlay = new OverlayWindow(widget);
        var handle = new WindowInteropHelper(overlay).EnsureHandle();
        overlay.CaptureExcluded = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && SetWindowDisplayAffinity(handle, 0x11);
        if (_recorder is not null && !overlay.CaptureExcluded)
        {
            overlay.Close();
            SnapError(T("OverlayDuringRecording"));
            return null;
        }

        overlay.ActionRequested += async action => await RunOverlayActionAsync(action);
        overlay.AppVolumeRequested += (process, percent, muted) =>
        {
            if (!WindowsAppMixer.Change(process, percent, muted)) SnapError(T("Unavailable"));
            RefreshOverlay();
        };
        overlay.ScenarioRequested += RunScenario;
        overlay.PinRequested += PinOverlayWidget;
        overlay.MonitorRequested += MoveOverlayToNextMonitor;
        overlay.LocationChanged += (_, _) =>
        {
            if (widget is not { } key || !_pinnedWidgets.ContainsKey(key) || _allowClose) return;
            _overlayPositionUpdates.Add(key);
            _overlayPositionTimer.Stop();
            _overlayPositionTimer.Start();
        };
        overlay.WidgetChanged += RefreshOverlay;
        overlay.Closed += (_, _) =>
        {
            _overlayWindows.Remove(overlay);
            if (ReferenceEquals(_overlayPanel, overlay)) _overlayPanel = null;
            if (widget is { } key)
            {
                _pinnedWidgets.Remove(key);
                _overlayPositionUpdates.Remove(key);
                if (!_allowClose) { _preferences.OverlayPlacements.RemoveAll(item => item.Widget == key); TrySavePreferences(); }
            }
            if (_overlayWindows.Count == 0) _widgetTimer.Stop();
        };
        _overlayWindows.Add(overlay);
        overlay.UpdateScenarios(_preferences.Scenarios.ToArray());
        PlaceOverlay(overlay, screen, position);
        overlay.Show();
        if (position is not null) PlaceOverlay(overlay, screen, position);
        RefreshOverlay();
        _widgetTimer.Start();
        return overlay;
    }

    private void PinOverlayWidget(OverlayWidget widget)
    {
        if (_pinnedWidgets.TryGetValue(widget, out var existing)) { existing.Activate(); return; }
        var cursor = Forms.Screen.FromPoint(Forms.Cursor.Position);
        var other = Forms.Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName != cursor.DeviceName) ?? cursor;
        if (CreateOverlayWindow(widget, other) is { } overlay)
        {
            _pinnedWidgets.Add(widget, overlay);
            _overlayPositionUpdates.Add(widget);
            SaveOverlayPositions();
            _overlayPanel?.Close();
            overlay.Activate();
        }
    }

    private static void MoveOverlayToNextMonitor(OverlayWindow overlay)
    {
        var handle = new WindowInteropHelper(overlay).Handle;
        var current = Forms.Screen.FromHandle(handle);
        var screens = Forms.Screen.AllScreens;
        if (screens.Length < 2) return;
        var index = Array.FindIndex(screens, screen => screen.DeviceName == current.DeviceName);
        PlaceOverlay(overlay, screens[(index + 1) % screens.Length]);
    }

    private static void PlaceOverlay(OverlayWindow overlay, Forms.Screen screen, OverlayPlacement? position = null)
    {
        const uint noSize = 1, noZOrder = 4, noActivate = 16;
        var handle = new WindowInteropHelper(overlay).Handle;
        var area = screen.WorkingArea;
        SetWindowPos(handle, IntPtr.Zero, area.Left + 12, area.Top + 12, 0, 0, noSize | noZOrder | noActivate);
        var dpi = VisualTreeHelper.GetDpi(overlay);
        overlay.Width = Math.Min(460, (area.Width - 24) / dpi.DpiScaleX);
        overlay.MaxHeight = Math.Min(650, (area.Height - 24) / dpi.DpiScaleY);
        var width = (int)Math.Round(overlay.Width * dpi.DpiScaleX);
        var x = area.Left + (area.Width - width) / 2;
        var y = area.Top + 14;
        if (position is { } saved && double.IsFinite(saved.X) && double.IsFinite(saved.Y))
        {
            x = area.Left + Math.Clamp((int)Math.Round(Math.Clamp(saved.X, 0, 1) * area.Width), 0, Math.Max(0, area.Width - width));
            var height = Math.Max(90, (int)Math.Ceiling(overlay.ActualHeight * dpi.DpiScaleY));
            y = area.Top + Math.Clamp((int)Math.Round(Math.Clamp(saved.Y, 0, 1) * area.Height), 0, Math.Max(0, area.Height - height));
        }
        SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, noSize | noZOrder | noActivate);
    }

    private void SaveOverlayPositions()
    {
        _overlayPositionTimer.Stop();
        if (_overlayPositionUpdates.Count == 0) return;
        foreach (var key in _overlayPositionUpdates)
        {
            if (!_pinnedWidgets.TryGetValue(key, out var window)) continue;
            var screen = Forms.Screen.FromHandle(new WindowInteropHelper(window).Handle);
            var area = screen.WorkingArea;
            var point = window.PointToScreen(default);
            if (area.Width <= 0 || area.Height <= 0) continue;
            _preferences.OverlayPlacements.RemoveAll(item => item.Widget == key);
            _preferences.OverlayPlacements.Add(new(key, screen.DeviceName,
                Math.Clamp((point.X - area.Left) / area.Width, 0, 1), Math.Clamp((point.Y - area.Top) / area.Height, 0, 1)));
        }
        _overlayPositionUpdates.Clear();
        TrySavePreferences();
    }

    private async Task RunOverlayActionAsync(OverlayAction action)
    {
        switch (action)
        {
            case OverlayAction.Quieter: AdjustVolume(-1); break;
            case OverlayAction.Louder: AdjustVolume(1); break;
            case OverlayAction.Mute: ToggleMute(); break;
            case OverlayAction.Screenshot: await TakeSnapshotAsync(_overlayTarget, output: SnapOutput.Clipboard); break;
            case OverlayAction.Ocr: await TakeSnapshotAsync(_overlayTarget, output: SnapOutput.Text); break;
            case OverlayAction.Record: await ToggleRecordingAsync(_overlayTarget); break;
            case OverlayAction.Replay:
                if (_recorder is { Replay: true }) await StopRecordingAsync();
                else if (_recorder is null) await StartRecordingAsync(_overlayTarget, replay: true);
                break;
            case OverlayAction.SaveReplay: await SaveReplayAsync(); break;
            case OverlayAction.ManageScenarios: _overlayPanel?.Close(); OpenScenarios(); break;
            case OverlayAction.Clip: _overlayPanel?.Close(); ShowQuickClip(_overlayTarget); break;
        }
        RefreshOverlay();
    }

    private async void RefreshOverlay()
    {
        var visible = _overlayWindows.Where(window => window.IsVisible).ToArray();
        if (visible.Length == 0) return;
        var status = SnapRecorderState.Text;
        foreach (var window in visible)
            window.UpdateCapture(status, _recorder is not null, _recorder?.Replay == true, _captureBusy || _recordStopping, _replaySaving,
                _recorder?.ReplaySeconds ?? _preferences.Recording.ReplaySeconds);
        if (_overlayAudioRefreshing || !visible.Any(window => window.Widget == OverlayWidget.Sound)) return;
        _overlayAudioRefreshing = true;
        try
        {
            var data = await Task.Run(() => (WindowsVolume.ReadState(), WindowsAppMixer.Read()));
            foreach (var window in _overlayWindows.Where(window => window.IsVisible && window.Widget == OverlayWidget.Sound))
                window.UpdateSound(data.Item1, data.Item2);
        }
        finally { _overlayAudioRefreshing = false; }
    }

    private void RefreshOverlayScenarios()
    {
        var scenarios = _preferences.Scenarios.ToArray();
        foreach (var window in _overlayWindows) window.UpdateScenarios(scenarios);
    }

    private Action SuspendOverlays()
    {
        var windows = _overlayWindows.Where(window => window.IsVisible).ToArray();
        foreach (var window in windows) window.Hide();
        return () =>
        {
            if (_allowClose) return;
            foreach (var window in windows)
                if (_overlayWindows.Contains(window) && !window.IsVisible && (_recorder is null || window.CaptureExcluded)) window.Show();
            RefreshOverlay();
        };
    }

    private void CloseOverlays()
    {
        SaveOverlayPositions();
        _widgetTimer.Stop();
        foreach (var window in _overlayWindows.ToArray()) window.Close();
    }
}
