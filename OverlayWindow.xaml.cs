using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace EnigmaControl;

internal enum OverlayWidget { Sound, Capture, Workspace }
internal enum OverlayAction { Quieter, Louder, Mute, Screenshot, Ocr, Record, Replay, SaveReplay, ManageScenarios, Clip }

public partial class OverlayWindow : Window
{
    private WindowsAppMixer.Row[] _audioRows = [];
    internal OverlayWidget Widget { get; private set; }
    internal bool CaptureExcluded { get; set; }
    internal event Action<OverlayAction>? ActionRequested;
    internal event Action<uint, int?, bool?>? AppVolumeRequested;
    internal event Action<DeskScenario>? ScenarioRequested;
    internal event Action<OverlayWindow>? MonitorRequested;
    internal event Action<OverlayWidget>? PinRequested;
    internal event Action? WidgetChanged;

    internal OverlayWindow(OverlayWidget? pinned = null)
    {
        InitializeComponent();
        Tabs.Visibility = PinWidget.Visibility = pinned is null ? Visibility.Visible : Visibility.Collapsed;
        ShowWidget(pinned ?? OverlayWidget.Capture);
        if (pinned is { } widget)
        {
            var label = UiLanguage.T(widget switch { OverlayWidget.Sound => "OverlaySound", OverlayWidget.Capture => "OverlayCapture", _ => "OverlayWorkspace" });
            Title = OverlayTitle.Text = $"Enigma · {label}";
        }
    }

    private void ShowWidget(OverlayWidget widget)
    {
        Widget = widget;
        SoundTab.IsChecked = widget == OverlayWidget.Sound;
        CaptureTab.IsChecked = widget == OverlayWidget.Capture;
        WorkspaceTab.IsChecked = widget == OverlayWidget.Workspace;
        SoundPanel.Visibility = widget == OverlayWidget.Sound ? Visibility.Visible : Visibility.Collapsed;
        CapturePanel.Visibility = widget == OverlayWidget.Capture ? Visibility.Visible : Visibility.Collapsed;
        WorkspacePanel.Visibility = widget == OverlayWidget.Workspace ? Visibility.Visible : Visibility.Collapsed;
        WidgetChanged?.Invoke();
    }

    internal void UpdateSound(WindowsVolume.AudioState? master, WindowsAppMixer.Row[]? rows)
    {
        MasterVolume.Text = master is { } state ? $"{state.Percent}%" : "—";
        SystemMute.Content = UiLanguage.T(master?.Muted == true ? "Unmute" : "Mute");
        SystemMute.IsEnabled = master is not null;
        var next = rows ?? [];
        NoApps.Text = UiLanguage.T(rows is null ? "Unavailable" : "MixerNoApps");
        NoApps.Visibility = next.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_audioRows.SequenceEqual(next)) Apps.ItemsSource = _audioRows = next;
    }

    internal void UpdateCapture(string status, bool active, bool replay, bool busy, bool savingReplay, int replaySeconds)
    {
        CaptureState.Text = status;
        RecordAction.Content = UiLanguage.T(active ? "SnapStop" : "SnapRecord");
        ReplayAction.Content = UiLanguage.T(replay ? "SnapStopBuffer" : "SnapBuffer");
        RecordAction.IsEnabled = !busy;
        ReplayAction.IsEnabled = !busy && (!active || replay);
        SaveReplayAction.IsEnabled = replay && !savingReplay && !busy;
        SaveReplayAction.Content = string.Format(UiLanguage.T("SaveReplayLength"), replaySeconds);
    }

    internal void UpdateScenarios(IReadOnlyList<DeskScenario> scenarios)
    {
        var selected = (ScenarioPicker.SelectedItem as DeskScenario)?.Id;
        ScenarioPicker.ItemsSource = scenarios;
        ScenarioPicker.SelectedItem = scenarios.FirstOrDefault(item => item.Id == selected) ?? scenarios.FirstOrDefault();
        ScenarioHint.Visibility = scenarios.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ScenarioPicker.Visibility = scenarios.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UpdateScenarioAction();
    }

    private void ScenarioPicker_Changed(object sender, SelectionChangedEventArgs e) => UpdateScenarioAction();
    private void UpdateScenarioAction() { if (ScenarioAction is not null) ScenarioAction.IsEnabled = ScenarioPicker.SelectedItem is DeskScenario; }
    private void Scenario_Click(object sender, RoutedEventArgs e) { if (ScenarioPicker.SelectedItem is DeskScenario scenario) ScenarioRequested?.Invoke(scenario); }
    private void ManageScenarios_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.ManageScenarios);
    private void SoundTab_Click(object sender, RoutedEventArgs e) => ShowWidget(OverlayWidget.Sound);
    private void CaptureTab_Click(object sender, RoutedEventArgs e) => ShowWidget(OverlayWidget.Capture);
    private void WorkspaceTab_Click(object sender, RoutedEventArgs e) => ShowWidget(OverlayWidget.Workspace);
    private void Quieter_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Quieter);
    private void Louder_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Louder);
    private void SystemMute_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Mute);
    private void QuickSnap_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Screenshot);
    private void ReadText_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Ocr);
    private void Record_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Record);
    private void Replay_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Replay);
    private void SaveReplay_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.SaveReplay);
    private void Clip_Click(object sender, RoutedEventArgs e) => ActionRequested?.Invoke(OverlayAction.Clip);
    private void PinWidget_Click(object sender, RoutedEventArgs e) => PinRequested?.Invoke(Widget);
    private void MoveOverlay_Click(object sender, RoutedEventArgs e) => MonitorRequested?.Invoke(this);
    private void CloseOverlay_Click(object sender, RoutedEventArgs e) => Close();

    private void AppDown_Click(object sender, RoutedEventArgs e) => ChangeApp(sender, -5);
    private void AppUp_Click(object sender, RoutedEventArgs e) => ChangeApp(sender, 5);
    private void AppMute_Click(object sender, RoutedEventArgs e) => ChangeApp(sender, null);

    private void ChangeApp(object sender, int? step)
    {
        if (sender is not FrameworkElement { DataContext: WindowsAppMixer.Row row }) return;
        if (step is { } delta) AppVolumeRequested?.Invoke(row.ProcessId, Math.Clamp(row.Percent + delta, 0, 100), null);
        else AppVolumeRequested?.Invoke(row.ProcessId, null, !row.Muted);
    }

    private void DragOverlay(object sender, System.Windows.Input.MouseButtonEventArgs e)
    { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); }

    private void OnOverlayKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || ScenarioPicker.IsDropDownOpen) return;
        e.Handled = true;
        Close();
    }
}
