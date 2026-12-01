using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace EnigmaControl;

public partial class MainWindow
{
    private sealed record AppActivation(ScenarioRule Rule, DeskScenario Applied, DeskScenario Previous);
    private readonly DispatcherTimer _ruleTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly HashSet<Guid> _handledAppRules = [];
    private HashSet<string> _ruleDisplays = [];
    private AppActivation? _appActivation;
    private bool _suggestionFromApp;
    private bool _updatingRules;

    private void StartRules()
    {
        _ruleDisplays = ConnectedDisplayNames();
        _ruleTimer.Tick += (_, _) => EvaluateRules();
        _ruleTimer.Start();
    }

    private static HashSet<string> ConnectedDisplayNames() => Forms.Screen.AllScreens.Select(screen => screen.DeviceName).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool IsAppRunning(string name)
    {
        var processes = Process.GetProcessesByName(name);
        try { return processes.Any(process => process.Id != Environment.ProcessId); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private void EvaluateRules()
    {
        if (_allowClose || _captureBusy || _layoutRollback is not null) return;
        var rules = _preferences.ScenarioRules.Where(rule => rule.Enabled).ToArray();
        var displays = ConnectedDisplayNames();
        foreach (var rule in rules.Where(rule => rule.Event == "Monitor" && displays.Contains(rule.Trigger) && !_ruleDisplays.Contains(rule.Trigger)))
        {
            if (_preferences.Scenarios.FirstOrDefault(scenario => scenario.Id == rule.ScenarioId) is { } scenario)
            { SuggestScenario(scenario); break; }
        }
        _ruleDisplays = displays;

        var running = rules.Where(rule => rule.Event == "App" && IsAppRunning(rule.Trigger)).ToArray();
        _handledAppRules.RemoveWhere(id => !running.Any(rule => rule.Id == id));
        if (_appActivation is { } active)
        {
            if (running.Any(rule => rule == active.Rule)) return;
            RestoreAutomaticScenario();
        }
        foreach (var rule in running)
        {
            if (!_handledAppRules.Add(rule.Id)) continue;
            if (_preferences.Scenarios.FirstOrDefault(item => item.Id == rule.ScenarioId) is not { } scenario) continue;
            var beforeAudio = scenario.Audio is null ? null : WindowsVolume.ReadState();
            var before = new DeskScenario(Guid.Empty, scenario.Name, null,
                beforeAudio is { } audio ? new AudioScene("", audio.Percent, audio.Muted) : null,
                _preferences.SnapMode, scenario.UseAudioInputs, _preferences.SnapMicrophone, _preferences.SnapSystemAudio,
                _preferences.SnapHotkeyClipboardOnly);
            var applied = scenario with { Layout = null };
            if (!ApplyScenarioSettings(applied)) { RuleStatus.Text = T("ScenarioApplyFailed"); continue; }
            _appActivation = new(rule, applied, before);
            RuleStatus.Text = $"{T("Applied")} · {scenario.Name}";
            if (scenario.Layout is { Length: > 0 }) SuggestScenario(scenario with { Audio = null, SnapMode = null, UseAudioInputs = false, ClipboardHotkey = null }, fromApp: true);
            break;
        }
    }

    private DeskScenario? _suggestion;

    private void SuggestScenario(DeskScenario scenario, bool fromApp = false)
    {
        _suggestion = scenario;
        _suggestionFromApp = fromApp;
        RuleProposal.IsEnabled = true;
        RuleStatus.Text = $"{T("RuleProposal")} · {scenario.Name}";
        _tray.ShowBalloonTip(3900, T("RulesTitle"), RuleStatus.Text, Forms.ToolTipIcon.Info);
        RebuildTrayMenu();
    }

    private void OpenRuleProposal_Click(object sender, RoutedEventArgs e) => OpenRuleProposal();

    private void OpenRuleProposal()
    {
        if (_suggestion is not { } scenario || _captureBusy || _layoutRollback is not null) return;
        _suggestion = null;
        RuleProposal.IsEnabled = false;
        RebuildTrayMenu();
        if (!_preferences.Scenarios.Any(item => item.Id == scenario.Id)) return;
        if (!IsVisible || WindowState == WindowState.Minimized) ShowFromTray();
        RunScenario(scenario);
    }

    private void RestoreAutomaticScenario()
    {
        if (_appActivation is not { } active) return;
        var applied = active.Applied;
        var audio = applied.Audio is { } target && WindowsVolume.ReadState() == new WindowsVolume.AudioState(target.Percent, target.Muted)
            ? active.Previous.Audio : null;
        var restoreInput = applied.UseAudioInputs && _preferences.SnapMicrophone == applied.Microphone && _preferences.SnapSystemAudio == applied.SystemAudio;
        var snapMode = applied.SnapMode == _preferences.SnapMode ? active.Previous.SnapMode : null;
        bool? clipboard = applied.ClipboardHotkey == _preferences.SnapHotkeyClipboardOnly ? active.Previous.ClipboardHotkey : null;
        var previous = active.Previous with { Audio = audio, SnapMode = snapMode, ClipboardHotkey = clipboard, UseAudioInputs = restoreInput };
        _appActivation = null;
        if (_suggestionFromApp && _suggestion?.Id == applied.Id)
        {
            _suggestion = null;
            RuleProposal.IsEnabled = false;
            if (!_allowClose) RebuildTrayMenu();
        }
        if (!ApplyScenarioSettings(previous)) RuleStatus.Text = T("ScenarioApplyFailed");
        else RuleStatus.Text = T("Reverted");
    }

    private sealed record RuleRow(ScenarioRule Rule, string Label);

    private void RefreshRuleView()
    {
        _updatingRules = true;
        try
        {
            var selected = (RuleList.SelectedItem as RuleRow)?.Rule.Id;
            var eventType = (RuleEvent.SelectedItem as Choice)?.Value ?? "App";
            var destination = (RuleScenario.SelectedItem as DeskScenario)?.Id;
            SetChoices(RuleEvent, [new("App", T("RuleApp")), new("Monitor", T("RuleMonitor"))], eventType);
            RuleScenario.ItemsSource = _preferences.Scenarios.ToArray();
            RuleScenario.SelectedItem = _preferences.Scenarios.FirstOrDefault(scenario => scenario.Id == destination) ?? _preferences.Scenarios.FirstOrDefault();
            var selectedMonitor = (RuleDisplay.SelectedItem as Choice)?.Value ?? "";
            SetChoices(RuleDisplay, Forms.Screen.AllScreens.Select((screen, index) => new Choice(screen.DeviceName, $"{T("Screen")} {index + 1} · {screen.Bounds.Width} × {screen.Bounds.Height}")), selectedMonitor);
            var rows = _preferences.ScenarioRules.Select(rule => new RuleRow(rule,
                $"{(rule.Enabled ? "" : T("Off") + " · ")}{rule.Trigger} → {_preferences.Scenarios.FirstOrDefault(s => s.Id == rule.ScenarioId)?.Name ?? "—"}")).ToArray();
            RuleList.ItemsSource = rows;
            RuleList.SelectedItem = rows.FirstOrDefault(item => item.Rule.Id == selected) ?? rows.FirstOrDefault();
        }
        finally { _updatingRules = false; }
        UpdateRuleControls();
    }

    private void RuleChoice_Changed(object sender, SelectionChangedEventArgs e)
    { if (!_updatingRules && RuleAppName is not null && RuleDisplay is not null) UpdateRuleControls(); }

    private void UpdateRuleControls()
    {
        var app = (RuleEvent.SelectedItem as Choice)?.Value != "Monitor";
        RuleAppName.Visibility = app ? Visibility.Visible : Visibility.Collapsed;
        RuleDisplay.Visibility = app ? Visibility.Collapsed : Visibility.Visible;
        RuleToggle.IsEnabled = RuleDelete.IsEnabled = RuleList.SelectedItem is RuleRow;
    }

    private void SaveRule_Click(object sender, RoutedEventArgs e)
    {
        if (RuleEvent.SelectedItem is not Choice type || RuleScenario.SelectedItem is not DeskScenario scenario) return;
        var trigger = type.Value == "App" ? RuleAppName.Text.Trim() : (RuleDisplay.SelectedItem as Choice)?.Value;
        if (type.Value == "App" && !string.IsNullOrEmpty(trigger))
        {
            trigger = Path.GetFileName(trigger.Trim('"'));
            if (trigger.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) trigger = trigger[..^4];
        }
        if (string.IsNullOrWhiteSpace(trigger) || trigger.Length > 128) { RuleStatus.Text = T("RuleNeedTrigger"); return; }
        var rules = _preferences.ScenarioRules;
        var existing = rules.FirstOrDefault(rule => rule.Event == type.Value && rule.Trigger.Equals(trigger, StringComparison.OrdinalIgnoreCase));
        var candidate = new ScenarioRule(existing?.Id ?? Guid.NewGuid(), scenario.Id, type.Value, trigger);
        CommitRules(rules.Where(rule => rule.Id != candidate.Id).Append(candidate).ToList());
    }

    private void ToggleRule_Click(object sender, RoutedEventArgs e)
    {
        if (RuleList.SelectedItem is RuleRow selected)
            CommitRules(_preferences.ScenarioRules.Select(rule => rule.Id == selected.Rule.Id ? rule with { Enabled = !rule.Enabled } : rule).ToList());
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (RuleList.SelectedItem is RuleRow selected)
            CommitRules(_preferences.ScenarioRules.Where(rule => rule.Id != selected.Rule.Id).ToList());
    }

    private void CommitRules(List<ScenarioRule> rules)
    {
        var previous = _preferences.ScenarioRules;
        _preferences.ScenarioRules = rules;
        if (!TrySavePreferences()) { _preferences.ScenarioRules = previous; RuleStatus.Text = T("LocalSaveError"); return; }
        RefreshRuleView();
        RuleStatus.Text = T("Saved");
        EvaluateRules();
    }
}
