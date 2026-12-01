using System.IO;
using System.Text.Json;
using System.Windows;

namespace EnigmaControl;

public partial class MainWindow
{
    private sealed record ProfileBackup(int Format, WorkspaceProfile[] Displays, ArrangementProfile[] Layouts, AudioScene[] Audio,
        DeskScenario[]? Scenarios = null, ScenarioRule[]? Rules = null, Guid? ScenarioHotkeyId = null);
    private static readonly JsonSerializerOptions BackupJson = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };
    private const int MaxBackupBytes = 2 * 1024 * 1024;

    private void ExportProfiles_Click(object sender, RoutedEventArgs e) => ExportProfiles();
    private void ImportProfiles_Click(object sender, RoutedEventArgs e) => ImportProfiles();

    private void ExportProfiles()
    {
        Navigate(WorkspacesPage, NavWorkspaces);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = T("ExportProfiles"), Filter = "JSON (*.json)|*.json", DefaultExt = ".json",
            FileName = $"enigma-control-profiles-{DateTime.Today:yyyy-MM-dd}.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        var scenarioIds = _preferences.Scenarios.Select(item => item.Id).ToHashSet();
        var backup = new ProfileBackup(2, _preferences.Workspaces.ToArray(), _preferences.Arrangements.ToArray(), _preferences.AudioScenes.ToArray(),
            _preferences.Scenarios.ToArray(), _preferences.ScenarioRules.Where(item => scenarioIds.Contains(item.ScenarioId)).ToArray(),
            _preferences.ScenarioHotkeyId is { } assigned && scenarioIds.Contains(assigned) ? assigned : null);
        var pending = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var data = JsonSerializer.SerializeToUtf8Bytes(backup, BackupJson);
            if (data.Length > MaxBackupBytes)
            {
                BackupStatus.Text = T("BackupError");
                return;
            }
            File.WriteAllBytes(pending, data);
            File.Move(pending, dialog.FileName, overwrite: true);
            BackupStatus.Text = T("BackupSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            BackupStatus.Text = T("BackupError");
        }
        finally
        {
            try { File.Delete(pending); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void ImportProfiles()
    {
        Navigate(WorkspacesPage, NavWorkspaces);
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = T("ImportProfiles"), Filter = "JSON (*.json)|*.json", CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var stream = File.OpenRead(dialog.FileName);
            if (stream.Length > MaxBackupBytes) throw new InvalidDataException();
            var backup = JsonSerializer.Deserialize<ProfileBackup>(stream, BackupJson);
            if (!IsValidBackup(backup)) throw new InvalidDataException();
            MergeBackup(backup!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            BackupStatus.Text = T("BackupError");
        }
    }

    private static bool IsValidBackup(ProfileBackup? backup)
    {
        if (backup is not { Format: 1 or 2, Displays: not null, Layouts: not null, Audio: not null } ||
            !backup.Displays.All(profile => profile is not null && ValidName(profile.Name) && ValidDevice(profile.DeviceName) &&
                ValidMode(new(profile.Orientation, profile.Width, profile.Height, profile.X, profile.Y, profile.Frequency))) ||
            !backup.Layouts.All(profile => profile is not null && ValidName(profile.Name) && ValidLayout(profile.Screens)) ||
            !backup.Audio.All(ValidAudio))
            return false;
        if (backup.Format == 1) return true;
        if (backup.Scenarios is null || backup.Rules is null || !backup.Scenarios.All(ValidScenario)) return false;

        var ids = backup.Scenarios.Select(item => item.Id).ToHashSet();
        return ids.Count == backup.Scenarios.Length &&
            (backup.ScenarioHotkeyId is not { } assigned || ids.Contains(assigned)) &&
            backup.Rules.All(rule => rule is not null && rule.Id != Guid.Empty && ids.Contains(rule.ScenarioId) &&
                rule.Event is "App" or "Monitor" && ValidDevice(rule.Trigger)) &&
            backup.Rules.Select(rule => rule.Id).Distinct().Count() == backup.Rules.Length;
    }

    private static bool ValidLayout(DisplayRotation.ScreenLayout[]? screens) =>
        screens is { Length: > 0 and <= 32 } &&
        screens.All(screen => screen is not null && ValidDevice(screen.Device) && ValidMode(screen.Mode)) &&
        screens.Count(screen => screen.Primary) == 1 &&
        screens.Select(screen => screen.Device).Distinct(StringComparer.OrdinalIgnoreCase).Count() == screens.Length &&
        MonitorMap.IsConnected(screens);

    private static bool ValidAudio(AudioScene? scene) =>
        scene is not null && ValidName(scene.Name) && scene.Percent is >= 0 and <= 100;

    private static bool ValidScenario(DeskScenario? scenario) =>
        scenario is not null && scenario.Id != Guid.Empty && ValidName(scenario.Name) &&
        (scenario.Layout is null || ValidLayout(scenario.Layout)) &&
        (scenario.Audio is null || ValidAudio(scenario.Audio)) &&
        scenario.SnapMode is null or "Area" or "AllDisplays" or "Monitor" or "Window";

    private static bool ValidDevice(string? device) => !string.IsNullOrWhiteSpace(device) && device.Length <= 128;
    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 128;
    private static bool ValidMode(DisplayModeSnapshot mode) =>
        mode.Orientation is >= 0 and <= 3 && mode.Width is > 0 and <= 32768 && mode.Height is > 0 and <= 32768 &&
        Math.Abs((long)mode.X) <= 100000 && Math.Abs((long)mode.Y) <= 100000 && mode.Frequency <= 10000;

    private void MergeBackup(ProfileBackup backup)
    {
        var displays = _preferences.Workspaces;
        var layouts = _preferences.Arrangements;
        var audio = _preferences.AudioScenes;
        var scenarios = _preferences.Scenarios;
        var rules = _preferences.ScenarioRules;
        var shortcut = _preferences.ScenarioHotkeyId;
        _preferences.Workspaces = Merge(displays, backup.Displays, item => $"{item.DeviceName}\0{item.Name}");
        _preferences.Arrangements = Merge(layouts, backup.Layouts, item => item.Name);
        _preferences.AudioScenes = Merge(audio, backup.Audio, item => item.Name);
        if (backup.Format == 2)
        {
            var merged = MergeScenarioBackup(scenarios, rules, backup.Scenarios!, backup.Rules!, backup.ScenarioHotkeyId);
            _preferences.Scenarios = merged.Scenarios;
            _preferences.ScenarioRules = merged.Rules;
            _preferences.ScenarioHotkeyId = shortcut ?? merged.Shortcut;
        }
        var count = _preferences.Workspaces.Count + _preferences.Arrangements.Count + _preferences.AudioScenes.Count
            - displays.Count - layouts.Count - audio.Count;
        if (!TrySavePreferences())
        {
            _preferences.Workspaces = displays;
            _preferences.Arrangements = layouts;
            _preferences.AudioScenes = audio;
            _preferences.Scenarios = scenarios;
            _preferences.ScenarioRules = rules;
            _preferences.ScenarioHotkeyId = shortcut;
            BackupStatus.Text = T("BackupError");
            return;
        }

        RefreshWorkspaces();
        RefreshLayoutProfiles();
        RefreshAudioScenes();
        RefreshScenarios();
        RefreshOverlayScenarios();
        RebuildTrayMenu();
        BackupStatus.Text = string.Format(T("BackupAdded"), count, _preferences.Scenarios.Count - scenarios.Count,
            _preferences.ScenarioRules.Count - rules.Count);
    }

    private static (List<DeskScenario> Scenarios, List<ScenarioRule> Rules, Guid? Shortcut) MergeScenarioBackup(
        List<DeskScenario> existingScenarios, List<ScenarioRule> existingRules, DeskScenario[] importedScenarios,
        ScenarioRule[] importedRules, Guid? importedShortcut)
    {
        var scenarios = new List<DeskScenario>(existingScenarios);
        var scenarioIds = scenarios.Select(item => item.Id).ToHashSet();
        var mapping = new Dictionary<Guid, Guid>();
        foreach (var scenario in importedScenarios)
        {
            var named = scenarios.FirstOrDefault(item => item.Name.Equals(scenario.Name, StringComparison.OrdinalIgnoreCase));
            if (named is not null)
            {
                mapping.Add(scenario.Id, named.Id);
                continue;
            }
            var id = scenarioIds.Contains(scenario.Id) ? Guid.NewGuid() : scenario.Id;
            scenarioIds.Add(id);
            mapping.Add(scenario.Id, id);
            scenarios.Add(scenario with { Id = id });
        }

        var rules = new List<ScenarioRule>(existingRules);
        var ruleIds = rules.Select(item => item.Id).ToHashSet();
        var triggers = rules.Select(item => $"{item.Event}\0{item.Trigger}").ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in importedRules)
        {
            if (!triggers.Add($"{rule.Event}\0{rule.Trigger}")) continue;
            var id = ruleIds.Contains(rule.Id) ? Guid.NewGuid() : rule.Id;
            ruleIds.Add(id);
            rules.Add(rule with { Id = id, ScenarioId = mapping[rule.ScenarioId] });
        }
        return (scenarios, rules, importedShortcut is { } key ? mapping[key] : null);
    }

    private static List<TItem> Merge<TItem>(List<TItem> existing, IEnumerable<TItem> incoming, Func<TItem, string> key)
    {
        var names = existing.Select(key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return existing.Concat(incoming.Where(item => names.Add(key(item)))).ToList();
    }
}
