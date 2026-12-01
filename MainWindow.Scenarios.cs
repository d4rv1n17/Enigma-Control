using System.Windows;
using System.Windows.Controls;

namespace EnigmaControl;

public partial class MainWindow
{
    private const int ScenarioHotkey = 49;
    private DeskScenario? _pendingScenario;
    private sealed record ScenarioOption<T>(string Label, T? Value) where T : class;

    private void OpenScenarios_Click(object sender, RoutedEventArgs e) => OpenScenarios();

    private void ScenarioTab_Click(object sender, RoutedEventArgs e) => ScenariosPage.ScrollToTop();

    private void OpenRules()
    {
        OpenScenarios();
        AutomaticScenarioTab.IsChecked = true;
        ScenariosPage.ScrollToTop();
    }

    private void OpenScenarios()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) ShowFromTray();
        Navigate(ScenariosPage, NavScenarios);
    }

    private void RefreshScenarios()
    {
        var selected = (ScenarioList.SelectedItem as DeskScenario)?.Id;
        ScenarioList.ItemsSource = _preferences.Scenarios.ToArray();
        ScenarioList.SelectedItem = _preferences.Scenarios.FirstOrDefault(item => item.Id == selected) ?? _preferences.Scenarios.FirstOrDefault();
        var none = T("ScenarioUnchanged");
        ScenarioLayout.ItemsSource = new[] { new ScenarioOption<ArrangementProfile>(none, null) }
            .Concat(_preferences.Arrangements.Select(item => new ScenarioOption<ArrangementProfile>(item.Name, item))).ToArray();
        ScenarioAudio.ItemsSource = new[] { new ScenarioOption<AudioScene>(none, null) }
            .Concat(_preferences.AudioScenes.Select(item => new ScenarioOption<AudioScene>(item.Label, item))).ToArray();
        ScenarioSnap.ItemsSource = new[] { new Choice("", none) }.Concat(SnapMode.Items.Cast<Choice>()).ToArray();
        ScenarioDelivery.ItemsSource = new[] { new Choice("", none), new Choice("History", T("PickerToHistory")), new Choice("Clipboard", T("PickerToClipboard")) };
        ScenarioLayout.SelectedIndex = ScenarioAudio.SelectedIndex = ScenarioSnap.SelectedIndex = ScenarioDelivery.SelectedIndex = 0;
        UpdateScenarioSelection();
        RefreshRuleView();
    }

    private void ScenarioSelection_Changed(object sender, SelectionChangedEventArgs e) => UpdateScenarioSelection();

    private void UpdateScenarioSelection()
    {
        if (ScenarioApply is null || ScenarioAssign is null || ScenarioDelete is null) return;
        var hasSelection = ScenarioList.SelectedItem is DeskScenario;
        ScenarioApply.IsEnabled = ScenarioAssign.IsEnabled = ScenarioDelete.IsEnabled = hasSelection;
        ScenarioAssign.Content = T(ScenarioList.SelectedItem is DeskScenario selected && selected.Id == _preferences.ScenarioHotkeyId
            ? "ScenarioUnassign" : "ScenarioAssign");
        var assigned = _preferences.Scenarios.FirstOrDefault(item => item.Id == _preferences.ScenarioHotkeyId);
        var key = ToolkitShortcut(ScenarioHotkey);
        var digit = ToolkitDigit(ScenarioHotkey);
        var binding = key.Length > 0 ? key : digit == 0 ? T("Off") : $"Ctrl+Shift+{digit} · {T("ShortcutUnavailable")}";
        ScenarioBinding.Text = assigned is null ? T("ScenarioNoBinding") : $"{assigned.Name} · {binding}";
    }

    private bool SaveScenarioChange(List<DeskScenario> scenarios, Guid? shortcut)
    {
        var previous = _preferences.Scenarios;
        var previousShortcut = _preferences.ScenarioHotkeyId;
        var previousRules = _preferences.ScenarioRules;
        var currentIds = scenarios.Select(item => item.Id).ToHashSet();
        _preferences.Scenarios = scenarios;
        _preferences.ScenarioHotkeyId = shortcut;
        _preferences.ScenarioRules = previousRules.Where(rule => currentIds.Contains(rule.ScenarioId)).ToList();
        if (!TrySavePreferences())
        {
            _preferences.Scenarios = previous;
            _preferences.ScenarioHotkeyId = previousShortcut;
            _preferences.ScenarioRules = previousRules;
            ShowScenarioStatus(T("LocalSaveError"));
            return false;
        }
        RebuildTrayMenu();
        RefreshOverlayScenarios();
        return true;
    }

    private void SaveScenario_Click(object sender, RoutedEventArgs e)
    {
        var name = ScenarioName.Text.Trim();
        if (name.Length == 0) { ShowScenarioStatus(T("EnterName")); ScenarioName.Focus(); return; }
        var layout = (ScenarioLayout.SelectedItem as ScenarioOption<ArrangementProfile>)?.Value;
        var audio = (ScenarioAudio.SelectedItem as ScenarioOption<AudioScene>)?.Value;
        var mode = (ScenarioSnap.SelectedItem as Choice)?.Value;
        bool? clipboard = (ScenarioDelivery.SelectedItem as Choice)?.Value switch { "Clipboard" => true, "History" => false, _ => null };
        var inputs = ScenarioInputs.IsChecked == true;
        if (layout is null && audio is null && string.IsNullOrEmpty(mode) && !inputs && clipboard is null)
        { ShowScenarioStatus(T("ScenarioPickSettings")); return; }
        var previous = _preferences.Scenarios.FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var scenario = new DeskScenario(previous?.Id ?? Guid.NewGuid(), name, layout?.Screens.ToArray(), audio,
            string.IsNullOrEmpty(mode) ? null : mode, inputs, (SnapMicrophone.SelectedItem as Choice)?.Value,
            (SnapSystemAudio.SelectedItem as Choice)?.Value, clipboard);
        var list = _preferences.Scenarios.Where(item => item.Id != scenario.Id).Prepend(scenario).ToList();
        if (!SaveScenarioChange(list, _preferences.ScenarioHotkeyId)) return;
        RefreshScenarios();
        ScenarioList.SelectedItem = scenario;
        ShowScenarioStatus($"{T("Saved")} · {name}");
    }

    private void DeleteScenario_Click(object sender, RoutedEventArgs e)
    {
        if (ScenarioList.SelectedItem is not DeskScenario scenario) return;
        var shortcut = _preferences.ScenarioHotkeyId == scenario.Id ? null : _preferences.ScenarioHotkeyId;
        if (!SaveScenarioChange(_preferences.Scenarios.Where(item => item.Id != scenario.Id).ToList(), shortcut)) return;
        RefreshScenarios();
        ShowScenarioStatus(T("Deleted"));
    }

    private void AssignScenario_Click(object sender, RoutedEventArgs e)
    {
        if (ScenarioList.SelectedItem is not DeskScenario scenario) return;
        Guid? shortcut = _preferences.ScenarioHotkeyId == scenario.Id ? null : scenario.Id;
        if (SaveScenarioChange(_preferences.Scenarios, shortcut)) UpdateScenarioSelection();
    }

    private void ApplyScenario_Click(object sender, RoutedEventArgs e)
    {
        if (ScenarioList.SelectedItem is DeskScenario scenario) RunScenario(scenario);
    }

    private void RunAssignedScenario()
    {
        if (_preferences.Scenarios.FirstOrDefault(item => item.Id == _preferences.ScenarioHotkeyId) is { } scenario) RunScenario(scenario);
    }

    private void RunScenario(DeskScenario scenario)
    {
        if (_layoutRollback is not null || _captureBusy) { ShowScenarioStatus(T("ScenarioBusy")); return; }
        if (scenario.Layout is { Length: > 0 } screens)
        {
            if (!PreviewArrangement(screens)) { ShowScenarioStatus(T("IncompatibleLayout")); return; }
            if (LayoutDirty)
            {
                ShowFromTray();
                if (TryApplyLayout()) _pendingScenario = scenario;
                else if (string.IsNullOrWhiteSpace(LayoutStatus.Text)) LayoutStatus.Text = T("ScenarioApplyFailed");
                return;
            }
        }
        ShowScenarioStatus(ApplyScenarioSettings(scenario) ? $"{T("Applied")} · {scenario.Name}" : T("ScenarioApplyFailed"));
    }

    private bool ApplyScenarioSettings(DeskScenario scenario)
    {
        var previousAudio = scenario.Audio is null ? null : WindowsVolume.ReadState();
        if (scenario.Audio is { } audio && (previousAudio is null || !WindowsVolume.ApplyState(new(audio.Percent, audio.Muted)))) return false;

        var previous = (_preferences.SnapMode, _preferences.SnapMicrophone, _preferences.SnapSystemAudio, _preferences.SnapHotkeyClipboardOnly);
        if (scenario.SnapMode is { } mode) _preferences.SnapMode = mode;
        if (scenario.ClipboardHotkey is { } clipboard) _preferences.SnapHotkeyClipboardOnly = clipboard;
        if (scenario.UseAudioInputs)
            (_preferences.SnapMicrophone, _preferences.SnapSystemAudio) = (scenario.Microphone, scenario.SystemAudio);
        if (!TrySavePreferences())
        {
            (_preferences.SnapMode, _preferences.SnapMicrophone, _preferences.SnapSystemAudio, _preferences.SnapHotkeyClipboardOnly) = previous;
            if (previousAudio is { } restore) WindowsVolume.ApplyState(restore);
            return false;
        }

        if (previousAudio is { } before) { _audioUndo = before; RefreshVolume(); }
        if (scenario.SnapMode is not null) RefreshSnapChoices();
        if (scenario.UseAudioInputs) SetAudioInputChoices(_recordingDevices);
        if (scenario.ClipboardHotkey is not null) RefreshToolkitShortcutLabels();
        return true;
    }

    private void ShowScenarioStatus(string message)
    {
        ScenarioStatus.Text = message;
        if (IsVisible && OverviewPage.IsVisible) LayoutStatus.Text = message;
        if (!IsVisible) _tray.ShowBalloonTip(2200, T("Scenarios"), message, System.Windows.Forms.ToolTipIcon.Info);
    }
}
