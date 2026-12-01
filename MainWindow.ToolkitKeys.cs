using System.Windows;
using System.Windows.Controls;

namespace EnigmaControl;

public partial class MainWindow
{
    private sealed record ToolkitBinding(int Id, string Label, int Default);
    private static readonly ToolkitBinding[] ToolkitBindings =
    [
        new(SnapPhotoHotkey, "SnapPicture", 1), new(SnapRecordHotkey, "SnapToggleRecording", 2),
        new(SnapReplayHotkey, "SaveConfiguredReplay", 3), new(SnapMarkerHotkey, "SnapMarker", 6),
        new(SnapClipboardHotkey, "QuickCapture", 7), new(ClipPickerHotkey, "ClipQuick", 4), new(ClipQueueHotkey, "ClipPasteNext", 5),
        new(ScenarioHotkey, "ScenarioRunAssigned", 8), new(OverlayHotkey, "OverlayTitle", 10), new(ScreenOcrHotkey, "ScreenOcr", 11)
    ];
    private static readonly (string Label, uint VirtualKey)[] ToolkitKeys =
    [
        ("", 0), ("1", 0x31), ("2", 0x32), ("3", 0x33), ("4", 0x34), ("5", 0x35), ("6", 0x36),
        ("7", 0x37), ("8", 0x38), ("9", 0x39), ("F9", 0x78), ("F10", 0x79), ("F7", 0x76), ("F8", 0x77)
    ];
    private readonly HashSet<int> _activeToolkitKeys = [];

    private int ToolkitDigit(int id)
    {
        if (_preferences.ToolkitKeys.TryGetValue(id, out var saved)) return Math.Clamp(saved, 0, ToolkitKeys.Length - 1);
        var preferred = ToolkitBindings.First(binding => binding.Id == id).Default;
        if (id != ScenarioHotkey) return preferred;
        var taken = ToolkitBindings.Where(binding => binding.Id != ScenarioHotkey).Select(binding => ToolkitDigit(binding.Id)).ToHashSet();
        return new[] { preferred, 9 }.FirstOrDefault(digit => !taken.Contains(digit));
    }

    private sealed record ShortcutRow(string Label, string Key, bool IsActive, string Status = "");

    private static string FormatToolkitShortcut(int key) => $"Ctrl+Shift+{ToolkitKeys[key].Label}";
    private string ToolkitShortcut(int id) => _activeToolkitKeys.Contains(id) ? FormatToolkitShortcut(ToolkitDigit(id)) : "";

    private ShortcutRow DescribeShortcut(ToolkitBinding binding)
    {
        var digit = ToolkitDigit(binding.Id);
        var active = _activeToolkitKeys.Contains(binding.Id);
        var key = digit > 0 ? FormatToolkitShortcut(digit) : T("Off");
        var label = binding.Id == SnapPhotoHotkey && _preferences.SnapHotkeyClipboardOnly ? "SnapHotkeyClipboard" : binding.Label;
        return new ShortcutRow(T(label), key, active, digit > 0 && !active ? T("ShortcutUnavailable") : "");
    }

    private void LoadToolkitKeys()
    {
        ToolkitCommand.ItemsSource = ToolkitBindings.Select(binding => new Choice(binding.Id.ToString(), T(binding.Label))).ToArray();
        ToolkitCommand.SelectedIndex = 0;
        SyncToolkitKeyPicker();
        RegisterToolkitHotkeys();
    }

    private void ToolkitCommand_Changed(object sender, SelectionChangedEventArgs e) => SyncToolkitKeyPicker();

    private void SyncToolkitKeyPicker()
    {
        if (ToolkitKey is null || ToolkitCommand?.SelectedItem is not Choice selected || !int.TryParse(selected.Value, out var id)) return;
        var options = Enumerable.Range(0, ToolkitKeys.Length).Select(key => new Choice(key.ToString(), key == 0 ? T("Off") : FormatToolkitShortcut(key))).ToArray();
        ToolkitKey.ItemsSource = options;
        ToolkitKey.SelectedItem = options[ToolkitDigit(id)];
    }

    private void SaveToolkitKey_Click(object sender, RoutedEventArgs e)
    {
        if (ToolkitCommand.SelectedItem is not Choice command || ToolkitKey.SelectedItem is not Choice key ||
            !int.TryParse(command.Value, out var id) || !int.TryParse(key.Value, out var digit)) return;
        if (digit > 0 && ToolkitBindings.Any(binding => binding.Id != id && ToolkitDigit(binding.Id) == digit))
        {
            ToolkitHotkeyStatus.Text = T("Duplicate");
            return;
        }
        _preferences.ToolkitKeys[id] = digit;
        TrySavePreferences();
        RegisterToolkitHotkeys();
    }

    private void RegisterToolkitHotkeys()
    {
        if (_source is null) return;
        var hwnd = _source.Handle;
        _activeToolkitKeys.Clear();
        foreach (var binding in ToolkitBindings) UnregisterHotKey(hwnd, binding.Id);
        var failures = new List<string>();
        foreach (var binding in ToolkitBindings)
        {
            var digit = ToolkitDigit(binding.Id);
            if (digit == 0) continue;
            if (RegisterHotKey(hwnd, binding.Id, ModControl | ModShift | ModNoRepeat, ToolkitKeys[digit].VirtualKey))
                _activeToolkitKeys.Add(binding.Id);
            else failures.Add(FormatToolkitShortcut(digit));
        }
        ToolkitHotkeyStatus.Text = failures.Count == 0 ? T("ShortcutOk") : $"{T("ShortcutError")} · {string.Join(", ", failures)}";
        RefreshToolkitShortcutLabels();
    }

    private void RefreshToolkitShortcutLabels()
    {
        var rows = ToolkitBindings.Select(DescribeShortcut).ToArray();
        SnapShortcutSummary.ItemsSource = rows[..5].Append(rows[^1]).ToArray();
        ClipShortcutSummary.ItemsSource = rows[5..7];
        UpdateScenarioSelection();
        QuickCaptureShortcut.Text = ToolkitShortcut(SnapClipboardHotkey);
        QuickCaptureKeyBadge.Visibility = QuickCaptureShortcut.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
