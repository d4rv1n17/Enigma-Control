using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using AudioState = EnigmaControl.WindowsVolume.AudioState;

namespace EnigmaControl;

public partial class MainWindow
{
    private AudioState? _audioUndo;
    private AudioState? _sliderStart;

    private void VolumeSlider_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        _sliderStart = WindowsVolume.ReadState();

    private void VolumeSlider_PreviewMouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        _sliderStart = null;

    private void VolumeSlider_LostMouseCapture(object sender, System.Windows.Input.MouseEventArgs e) =>
        _sliderStart = null;
    private Window? _volumeOverlay;
    private TextBlock? _overlayValue;
    private System.Windows.Controls.ProgressBar? _overlayBar;
    private readonly DispatcherTimer _overlayTimer = new() { Interval = TimeSpan.FromMilliseconds(1100) };

    private void OverlaySetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _preferences.ShowVolumeOverlay = OverlaySetting.IsChecked == true;
        TrySavePreferences();
        if (!_preferences.ShowVolumeOverlay) _volumeOverlay?.Hide();
    }

    private void ShowVolumeOverlay(AudioState state)
    {
        if (!_preferences.ShowVolumeOverlay || (IsVisible && WindowState != WindowState.Minimized && AudioPage.IsVisible)) return;
        if (_volumeOverlay is null) CreateVolumeOverlay();
        if (_volumeOverlay is null || _overlayValue is null || _overlayBar is null) return;

        _overlayValue.Text = state.Muted ? $"{T("MutedBadge")} · {state.Percent}%" : $"{T("Sound")} · {state.Percent}%";
        _overlayBar.Value = state.Muted ? 0 : state.Percent;
        if (!_volumeOverlay.IsVisible) OpenVolumeOverlay(_volumeOverlay);
        _overlayTimer.Stop();
        _overlayTimer.Start();
    }

    private static void OpenVolumeOverlay(Window overlay)
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).WorkingArea;
        var hwnd = new WindowInteropHelper(overlay).EnsureHandle();
        const uint noActivate = 0x0010, noZOrder = 0x0004, noSize = 0x0001;
        // Move the hidden HWND onto the monitor before measuring its DPI.
        SetWindowPos(hwnd, IntPtr.Zero, area.Left + area.Width / 2, area.Top + area.Height / 2, 0, 0,
            noActivate | noZOrder | noSize);
        var dpi = VisualTreeHelper.GetDpi(overlay);
        var width = (int)Math.Round(overlay.Width * dpi.DpiScaleX);
        var height = (int)Math.Round(overlay.Height * dpi.DpiScaleY);
        SetWindowPos(hwnd, IntPtr.Zero, area.Left + (area.Width - width) / 2, area.Bottom - height - 24,
            width, height, noActivate | noZOrder);
        overlay.Show();
    }

    private void CreateVolumeOverlay()
    {
        _overlayValue = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        _overlayBar = new System.Windows.Controls.ProgressBar
        {
            Height = 5, Maximum = 100, Margin = new Thickness(0, 9, 0, 0),
            Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"),
            Background = (System.Windows.Media.Brush)FindResource("Panel2Brush")
        };
        _volumeOverlay = new Window
        {
            Width = 284, Height = 70, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            ShowInTaskbar = false, ShowActivated = false, Topmost = true, AllowsTransparency = true,
            IsHitTestVisible = false, Background = System.Windows.Media.Brushes.Transparent,
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            Content = new Border
            {
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(16, 12, 16, 10),
                Background = (System.Windows.Media.Brush)FindResource("PanelBrush"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("LineBrush"),
                Child = new StackPanel { Children = { _overlayValue, _overlayBar } }
            }
        };
        _overlayTimer.Tick += (_, _) => { _overlayTimer.Stop(); _volumeOverlay?.Hide(); };
    }

    private void RefreshAudioScenes(string? selected = null)
    {
        selected ??= (AudioScenePicker.SelectedItem as AudioScene)?.Name;
        AudioScenePicker.ItemsSource = _preferences.AudioScenes.ToArray();
        AudioScenePicker.SelectedItem = _preferences.AudioScenes.FirstOrDefault(scene => scene.Name == selected)
            ?? _preferences.AudioScenes.FirstOrDefault();
        AudioSceneSelection_Changed(null, null);
    }

    private void AudioSceneSelection_Changed(object? sender, System.Windows.Controls.SelectionChangedEventArgs? e)
    {
        if (AudioSceneApply is null || AudioSceneDelete is null) return;
        AudioSceneApply.IsEnabled = AudioSceneDelete.IsEnabled = AudioScenePicker.SelectedItem is AudioScene;
    }

    private void SaveAudioScene_Click(object sender, RoutedEventArgs e)
    {
        var name = AudioSceneName.Text.Trim();
        if (name.Length == 0)
        {
            AudioMessage.Text = T("EnterName");
            AudioSceneName.Focus();
            return;
        }
        if (WindowsVolume.ReadState() is not { } state)
        {
            AudioMessage.Text = T("Unavailable");
            return;
        }

        var previous = _preferences.AudioScenes;
        _preferences.AudioScenes = previous.Where(scene => !scene.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            .Prepend(new AudioScene(name, state.Percent, state.Muted)).ToList();
        if (!TrySavePreferences())
        {
            _preferences.AudioScenes = previous;
            AudioMessage.Text = T("LocalSaveError");
            return;
        }
        RefreshAudioScenes(name);
        RebuildTrayMenu();
        AudioMessage.Text = $"{T("Saved")} · {name}";
        AudioSceneName.Clear();
    }

    private void ApplyAudioScene(AudioScene scene)
    {
        if (ChangeAudioState(new AudioState(scene.Percent, scene.Muted)))
            AudioMessage.Text = $"{T("Applied")} · {scene.Name}";
    }

    private void ApplyAudioScene_Click(object sender, RoutedEventArgs e)
    {
        if (AudioScenePicker.SelectedItem is AudioScene scene) ApplyAudioScene(scene);
    }

    private void DeleteAudioScene_Click(object sender, RoutedEventArgs e)
    {
        if (AudioScenePicker.SelectedItem is not AudioScene scene) return;
        var previous = _preferences.AudioScenes;
        _preferences.AudioScenes = previous.Where(item => !ReferenceEquals(item, scene)).ToList();
        if (!TrySavePreferences())
        {
            _preferences.AudioScenes = previous;
            AudioMessage.Text = T("LocalSaveError");
            return;
        }
        RefreshAudioScenes();
        RebuildTrayMenu();
        AudioMessage.Text = T("Deleted");
    }

    private bool ChangeAudioState(AudioState target)
    {
        if (WindowsVolume.ReadState() is not { } before || !WindowsVolume.ApplyState(target))
        {
            AudioMessage.Text = T("Unavailable");
            return false;
        }
        if (before != target) _audioUndo = before;
        AudioMessage.Text = "";
        RefreshVolume();
        ShowVolumeOverlay(target);
        return true;
    }

    private void UndoAudio_Click(object sender, RoutedEventArgs e)
    {
        if (_audioUndo is not { } target) return;
        if (!WindowsVolume.ApplyState(target))
        {
            AudioMessage.Text = T("Unavailable");
            return;
        }
        _audioUndo = null;
        AudioMessage.Text = T("AudioRestored");
        RefreshVolume();
    }
}
