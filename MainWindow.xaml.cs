using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace EnigmaControl;

public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const int RotateHotkeyId = 1, VolumeDownHotkeyId = 2, VolumeUpHotkeyId = 3;
    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModShift = 0x0004, ModNoRepeat = 0x4000;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "EnigmaControl";
    private static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EnigmaControl", "settings.json");
    private static readonly string LegacySettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EnigmaPivot", "settings.json");
    private static readonly HotkeyOption[] KeyOptions =
    [
        new(0x7B, "F12"), new(0x7A, "F11"), new(0x79, "F10"), new(0x78, "F9"), new(0x77, "F8"),
        new(0x56, "V"), new(0x42, "B"), new(0x52, "R"), new(0x54, "T"), new(0x47, "G"), new(0x48, "H")
    ];

    private readonly bool _backgroundStart;
    private readonly PreferencesStore _preferencesStore = new(SettingsPath, LegacySettingsPath);
    private readonly ControlPreferences _preferences;
    private PreferencesStore.LoadStatus _preferencesLoadStatus;
    private bool _preferenceSaveFailed;
    private readonly Forms.NotifyIcon _tray;
    private readonly Drawing.Icon _appIcon;
    private readonly System.Windows.Threading.DispatcherTimer _volumeTimer = new();
    private HwndSource? _source;
    private bool _allowClose, _initializing = true, _updatingVolume;
    private static string T(string key) => UiLanguage.T(key);
    private (string Device, DisplayModeSnapshot Mode)? _undo;
    private string _activeModifierLabel = "Ctrl + Alt";

    public MainWindow(bool backgroundStart)
    {
        _backgroundStart = backgroundStart;
        (_preferences, _preferencesLoadStatus) = _preferencesStore.Load();
        UiLanguage.Select(_preferences.Language);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(UiLanguage.Current);
        InitializeComponent();
        if (_backgroundStart) { ShowActivated = false; Opacity = 0; }
        IsVisibleChanged += (_, e) =>
        {
            if (!(bool)e.NewValue) return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (!IsVisible || _allowClose) return;
                UpdateSnapPreview();
                RefreshClips();
            });
        };
        InitializeLayoutEditor();
        InitializeOverlay();

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "enigma-control.ico");
        _appIcon = File.Exists(iconPath) ? new Drawing.Icon(iconPath) : Drawing.SystemIcons.Application;
        _tray = new Forms.NotifyIcon
        {
            Icon = _appIcon,
            Text = "Enigma Control · Ctrl+Alt+F12",
            ContextMenuStrip = CreateTrayMenu(),
            Visible = true
        };
        this.Icon = new BitmapImage(new Uri("pack://application:,,,/Assets/enigma-control.png"));
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowFromTray);
        _volumeTimer.Interval = TimeSpan.FromSeconds(2);
        _volumeTimer.Tick += (_, _) =>
        {
            if (!IsVisible || !AudioPage.IsVisible || WindowState == WindowState.Minimized) return;
            if (!VolumeSlider.IsMouseCaptureWithin) RefreshVolume();
            RefreshAppMixer();
        };
    }

    private Forms.ContextMenuStrip CreateTrayMenu()
    {
        var renderer = new TrayMenuRenderer(_appIcon);
        var menu = new Forms.ContextMenuStrip();
        TrayMenuRenderer.StylePopup(menu, renderer);

        TrayMenuRenderer.Command Command(string label, string glyph, EventHandler click, bool featured = false, bool exit = false)
        {
            var item = new TrayMenuRenderer.Command(label, glyph, featured, exit);
            item.Click += click;
            return item;
        }

        TrayMenuRenderer.Command Submenu(string label, string glyph)
        {
            var dropDown = new Forms.ToolStripDropDownMenu();
            TrayMenuRenderer.StylePopup(dropDown, renderer);
            return new TrayMenuRenderer.Command(label, glyph) { DropDown = dropDown };
        }

        menu.Items.Add(new TrayMenuRenderer.Brand());
        menu.Items.Add(Command(T("Open"), "\uE8A7", (_, _) => ShowFromTray(), featured: true));
        menu.Items.Add(Command(T("OverlayTitle"), "\uE7F4", (_, _) => ToggleOverlay()));
        if (_suggestion is not null) menu.Items.Add(Command(T("RuleProposal"), "\uE7F4", (_, _) => OpenRuleProposal()));
        menu.Items.Add(Command(T("Rotate"), "\uE7AD", (_, _) => ToggleOrientation()));

        if (_preferences.Workspaces.Count > 0)
        {
            var profiles = Submenu(T("Profiles"), "\uE8B7");
            foreach (var profile in _preferences.Workspaces)
                profiles.DropDownItems.Add(Command(profile.Name.Replace("&", "&&"), "\uE7F4", (_, _) => ApplyProfile(profile)));
            menu.Items.Add(profiles);
        }
        if (_preferences.Arrangements.Count > 0)
        {
            var layouts = Submenu(T("LayoutProfilesTitle"), "\uE7F4");
            foreach (var arranged in _preferences.Arrangements)
                layouts.DropDownItems.Add(Command(arranged.Name.Replace("&", "&&"), "\uE8B7", (_, _) =>
                {
                    ShowFromTray();
                    Navigate(OverviewPage, NavOverview);
                    PreviewArrangement(arranged.Screens);
                }));
            menu.Items.Add(layouts);
        }

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Command(T("Quieter"), "\uE738", (_, _) => AdjustVolume(-1)));
        menu.Items.Add(Command(T("Louder"), "\uE710", (_, _) => AdjustVolume(1)));
        menu.Items.Add(Command($"{T("Mute")} / {T("Unmute")}", "\uE74F", (_, _) => ToggleMute()));
        menu.Items.Add(Command(T("Mixer"), "\uE9E9", (_, _) => OpenAppMixer()));
        if (_preferences.Scenarios.Count > 0)
        {
            var scenarios = Submenu(T("ScenariosNav"), "\uE8B7");
            foreach (var scenario in _preferences.Scenarios)
                scenarios.DropDownItems.Add(Command(scenario.Name.Replace("&", "&&"), "\uE7F4", (_, _) => RunScenario(scenario)));
            menu.Items.Add(scenarios);
        }
        if (_preferences.AudioScenes.Count > 0)
        {
            var scenes = Submenu(T("AudioScenes"), "\uE767");
            foreach (var scene in _preferences.AudioScenes)
                scenes.DropDownItems.Add(Command(scene.Label.Replace("&", "&&"), "\uE767", (_, _) => ApplyAudioScene(scene)));
            menu.Items.Add(scenes);
        }

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Command(T("SnapNav"), "\uE722", (_, _) => { ShowFromTray(); Navigate(SnapPage, NavSnap); }));
        menu.Items.Add(Command(T("RecorderTitle"), "\uE7C8", (_, _) => OpenRecorder()));
        menu.Items.Add(Command(T("QuickCapture"), "\uE8C8", async (_, _) => await TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Clipboard)));
        menu.Items.Add(Command(T("ScreenOcr"), "\uE8A5", async (_, _) => await TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Text)));
        menu.Items.Add(Command(T("CapturePin"), "\uE718", async (_, _) => await TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Pin)));
        if (_pinnedSnaps.Count > 0) menu.Items.Add(Command(T("ClosePinnedSnaps"), "\uE77A", (_, _) => ClosePinnedSnaps()));
        menu.Items.Add(Command(T(_recorder is null ? "SnapRecord" : "SnapStop"), _recorder is null ? "\uE7C8" : "\uE71A",
            async (_, _) => await ToggleRecordingAsync(IntPtr.Zero), featured: _recorder is not null));
        if (_recorder is { Replay: true })
            menu.Items.Add(Command(string.Format(T("SaveReplayLength"), _recorder.ReplaySeconds), "\uE74E", async (_, _) => await SaveReplayAsync()));
        if (_recorder is { Replay: false })
            menu.Items.Add(Command(T("SnapMarker"), "\uE728", (_, _) => MarkRecording()));
        menu.Items.Add(Command(T("ClipQuick"), "\uE77F", (_, _) => ShowQuickClip(IntPtr.Zero)));
        menu.Items.Add(Command(T(_preferences.ClipEnabled ? "ClipPause" : "ClipResume"), _preferences.ClipEnabled ? "\uE769" : "\uE768",
            (_, _) => ToggleClipRecording()));

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(Command(T("Exit"), "\uE8BB", (_, _) => ExitApplication(), exit: true));
        return menu;
    }

    private void RebuildTrayMenu()
    {
        var oldMenu = _tray.ContextMenuStrip;
        _tray.ContextMenuStrip = CreateTrayMenu();
        oldMenu?.Dispose();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _source?.AddHook(HotkeyWndProc);
        var dark = 1;
        DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
        RegisterHotkeys();
        if (_source is not null)
        {
            EnableClipListener(_source.Handle);
        }
    }

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        CenterOnPrimaryDisplay();


        LanguagePicker.ItemsSource = new[] {
            new Choice("ru", "Русский"), new Choice("en", "English"), new Choice("es", "Español"),
            new Choice("de", "Deutsch"), new Choice("fr", "Français")
        };
        LanguagePicker.SelectedItem = LanguagePicker.Items.Cast<Choice>().First(x => x.Value == UiLanguage.Current);
        InitializeSnap();
        InitializeClip();
        LoadToolkitKeys();
        RefreshAudioScenes();
        RotateKeyPicker.ItemsSource = VolumeDownKeyPicker.ItemsSource = VolumeUpKeyPicker.ItemsSource = KeyOptions;
        try
        {
            using var startup = Registry.CurrentUser.OpenSubKey(RunKey);
            StartupCheck.IsChecked = startup?.GetValue(RunName) is string { Length: > 0 };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartupStatus.Text = T("StartupError");
        }
        OverlaySetting.IsChecked = _preferences.ShowVolumeOverlay;
        IntroSetting.IsChecked = _preferences.ShowIntro;
        MotionSetting.IsChecked = _preferences.AnimateInterface;
        MonitorEditor.AnimateSelection = MotionEnabled;
        InterfaceMotion.SetEnabled(this, MotionEnabled);
        RotateHotkeyCheck.IsChecked = _preferences.RotateHotkeyEnabled;
        VolumeHotkeysCheck.IsChecked = _preferences.VolumeHotkeysEnabled;
        RotateKeyPicker.SelectedItem = FindKey(_preferences.RotateKey);
        VolumeDownKeyPicker.SelectedItem = FindKey(_preferences.VolumeDownKey);
        VolumeUpKeyPicker.SelectedItem = FindKey(_preferences.VolumeUpKey);
        RefreshDisplays();
        SystemEvents.DisplaySettingsChanged += DisplaySettingsChanged;

        RefreshWorkspaces();
        RefreshVolume();
        _volumeTimer.Start();
        WelcomePanel.Visibility = _preferences.WelcomeDismissed ? Visibility.Collapsed : Visibility.Visible;
        Navigate(HomePage, NavHome);
        if (_backgroundStart) { Hide(); Opacity = 1; ShowActivated = true; }
        else TryPlayStartupIntro();
        UpdatePreferenceNotice(notifyTray: true);
        StartRules();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, RestorePinnedWidgets);
    }

    private IntPtr HotkeyWndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == ClipboardUpdate)
        {
            ReadClipboardChange();
            return IntPtr.Zero;
        }
        if (message != WmHotkey) return IntPtr.Zero;
        var target = DesktopCapture.GetForegroundWindow();
        switch (wParam.ToInt32())
        {
            case RotateHotkeyId: Dispatcher.BeginInvoke(ToggleOrientation); break;
            case VolumeDownHotkeyId: Dispatcher.BeginInvoke(() => AdjustVolume(-1)); break;
            case VolumeUpHotkeyId: Dispatcher.BeginInvoke(() => AdjustVolume(1)); break;
            case SnapPhotoHotkey: Dispatcher.BeginInvoke(async () => await TakeSnapshotAsync(target, fromHotkey: true)); break;
            case SnapClipboardHotkey: Dispatcher.BeginInvoke(async () => await TakeSnapshotAsync(target, output: SnapOutput.Clipboard)); break;
            case ScenarioHotkey: Dispatcher.BeginInvoke(RunAssignedScenario); break;
            case OverlayHotkey: Dispatcher.BeginInvoke(ToggleOverlay); break;
            case ScreenOcrHotkey: Dispatcher.BeginInvoke(async () => await TakeSnapshotAsync(target, output: SnapOutput.Text)); break;
            case SnapRecordHotkey: Dispatcher.BeginInvoke(async () => await ToggleRecordingAsync(target)); break;
            case SnapReplayHotkey: Dispatcher.BeginInvoke(async () => await SaveReplayAsync()); break;
            case SnapMarkerHotkey: Dispatcher.BeginInvoke(MarkRecording); break;
            case ClipPickerHotkey: Dispatcher.BeginInvoke(() => ShowQuickClip(target)); break;
            case ClipQueueHotkey: Dispatcher.BeginInvoke(async () => await PasteNextAsync(target)); break;
        }
        handled = true;
        return IntPtr.Zero;
    }

    private void RegisterHotkeys()
    {
        if (_source is null) return;
        var hwnd = _source.Handle;
        UnregisterHotKey(hwnd, RotateHotkeyId); UnregisterHotKey(hwnd, VolumeDownHotkeyId); UnregisterHotKey(hwnd, VolumeUpHotkeyId);
        var preferred = TryRegisterHotkeyGroup(hwnd, ModControl | ModAlt | ModNoRepeat, out var preferredFailures);
        var fallback = false;
        var failures = preferredFailures;
        if (!preferred)
        {
            UnregisterHotKey(hwnd, RotateHotkeyId); UnregisterHotKey(hwnd, VolumeDownHotkeyId); UnregisterHotKey(hwnd, VolumeUpHotkeyId);
            fallback = true;
            preferred = TryRegisterHotkeyGroup(hwnd, ModControl | ModShift | ModNoRepeat, out failures);
        }
        _activeModifierLabel = fallback ? "Ctrl + Shift" : "Ctrl + Alt";
        string Chord(uint key) => $"{_activeModifierLabel} + {FindKey(key)?.Label}";
        RotateCombinationLabel.Text = $"{T("Rotate")} · {Chord(_preferences.RotateKey)}";
        VolumeDownCombinationLabel.Text = $"{T("Quieter")} · {Chord(_preferences.VolumeDownKey)}";
        VolumeUpCombinationLabel.Text = $"{T("Louder")} · {Chord(_preferences.VolumeUpKey)}";
        VolumeHotkeySummary.ItemsSource = new[] { VolumeShortcut("Quieter", VolumeDownHotkeyId, _preferences.VolumeDownKey),
            VolumeShortcut("Louder", VolumeUpHotkeyId, _preferences.VolumeUpKey) };
        if (_tray is not null) _tray.Text = _preferences.RotateHotkeyEnabled ? $"Enigma Control · {Chord(_preferences.RotateKey)}" : "Enigma Control";
        HotkeyStatus.Text = preferred ? T("ShortcutOk") : $"{T("ShortcutError")} · {string.Join(", ", failures.Select(failure => $"{FindKey(failure.Key)?.Label} ({failure.Error})"))}";

        ShortcutRow VolumeShortcut(string label, int id, uint key)
        {
            var enabled = _preferences.VolumeHotkeysEnabled;
            var available = enabled && !failures.Any(failure => failure.Id == id);
            return new ShortcutRow(T(label), enabled ? Chord(key) : T("Off"), available, enabled && !available ? T("ShortcutUnavailable") : "");
        }
    }

    private bool TryRegisterHotkeyGroup(IntPtr hwnd, uint modifiers, out List<(int Id, uint Key, int Error)> failures)
    {
        var unavailable = new List<(int Id, uint Key, int Error)>();
        Register(RotateHotkeyId, _preferences.RotateKey, _preferences.RotateHotkeyEnabled);
        Register(VolumeDownHotkeyId, _preferences.VolumeDownKey, _preferences.VolumeHotkeysEnabled);
        Register(VolumeUpHotkeyId, _preferences.VolumeUpKey, _preferences.VolumeHotkeysEnabled);
        failures = unavailable;
        return failures.Count == 0;

        void Register(int id, uint key, bool enabled)
        {
            if (enabled && !RegisterHotKey(hwnd, id, modifiers, key))
                unavailable.Add((id, key, Marshal.GetLastWin32Error()));
        }
    }

    private void RefreshDisplays()
    {
        var current = DisplayPicker.SelectedItem as DisplayItem;
        var displays = DisplayRotation.ReadLayout().Select((screen, index) => (screen, index))
            .Select(item => new DisplayItem(item.screen.Device, $"{T("Screen")} {item.index + 1}",
                (int)item.screen.Mode.Width, (int)item.screen.Mode.Height)).ToArray();
        _initializing = true;
        DisplayPicker.ItemsSource = displays;
        DisplayPicker.SelectedItem = displays.FirstOrDefault(d => d.DeviceName == (_preferences.DeviceName ?? current?.DeviceName)) ?? displays.FirstOrDefault(d => !Forms.Screen.AllScreens.Any(screen => screen.DeviceName == d.DeviceName && screen.Primary)) ?? displays.FirstOrDefault();
        _initializing = false;
        DisplayPicker.IsEnabled = SelectedDisplay is not null;
        DisplaySummary.Visibility = SelectedDisplay is null ? Visibility.Visible : Visibility.Collapsed;
        if (SelectedDisplay is not null) UpdateDisplayInfo();
        else
        {
            DisplaySummary.Text = T("NoDisplay");
            OrientationLabel.Text = ResolutionLabel.Text = "";
            SetOrientationControls(false);
        }
        SyncMonitorEditor();
    }

    private DisplayItem? SelectedDisplay => DisplayPicker.SelectedItem as DisplayItem;

    private void UpdateDisplayInfo(bool rememberSelection = false)
    {
        if (SelectedDisplay is not { } display) return;
        if (rememberSelection && _preferences.DeviceName != display.DeviceName)
        {
            _preferences.DeviceName = display.DeviceName;
            TrySavePreferences();
        }
        var mode = DisplayRotation.GetCurrent(display.DeviceName);
        if (mode is null)
        {
            OrientationLabel.Text = T("ReadError");
            SetOrientationControls(false);
            return;
        }
        var snapshot = mode.Value;
        var orientationText = $"{T(snapshot.Orientation % 2 == 0 ? "Landscape" : "Portrait")} · {snapshot.Orientation * 90}°";
        OrientationLabel.Text = orientationText;
        foreach (var button in OrientationButtons.Children.OfType<Button>())
        {
            var active = Equals(button.Tag, snapshot.Orientation.ToString());
            button.BorderBrush = (System.Windows.Media.Brush)FindResource(active ? "Accent" : "Line");
            button.Foreground = (System.Windows.Media.Brush)FindResource(active ? "Accent" : "Text");
        }
        ResolutionLabel.Text = $"{snapshot.Width} × {snapshot.Height}  ·  {snapshot.Frequency} Hz";
        SetOrientationControls(true);
    }

    private void SetOrientationControls(bool enabled)
    {
        foreach (var button in OrientationButtons.Children.OfType<Button>()) button.IsEnabled = enabled;
        QuickRotate.IsEnabled = CaptureButton.IsEnabled = enabled;
        UndoButton.IsEnabled = _undo is { } last && Forms.Screen.AllScreens.Any(s => s.DeviceName == last.Device);
    }

    private void ApplyOrientation(int orientation)
    {
        if (_layoutRollback is not null) return;
        if (SelectedDisplay is not { } display || DisplayRotation.GetCurrent(display.DeviceName) is not { } previous)
        {
            ReportDisplayError("NoDisplay");
            return;
        }

        if (previous.Orientation == orientation) return;
        if (DisplayRotation.SetOrientation(display.DeviceName, orientation) is not null)
        {
            ReportDisplayError("ModeError");
            return;
        }

        _undo = (display.DeviceName, previous);
        UpdateDisplayInfo();
        StatusText.Text = T("Ready");
    }

    private void ToggleOrientation()
    {
        if (SelectedDisplay is not { } display || DisplayRotation.GetCurrent(display.DeviceName) is not { } mode)
        {
            ReportDisplayError("NoDisplay");
            return;
        }
        ApplyOrientation(mode.Orientation % 2 == 0 ? 1 : 0);
    }

    private void ReportDisplayError(string key)
    {
        StatusText.Text = T(key);
        if (!IsVisible) _tray.ShowBalloonTip(2500, "Enigma Control", T(key), Forms.ToolTipIcon.Warning);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_layoutRollback is not null) return;
        if (_undo is not { } previous) return;
        if (!Forms.Screen.AllScreens.Any(s => s.DeviceName == previous.Device))
        {
            ReportDisplayError("NoDisplay");
            return;
        }
        if (DisplayRotation.ApplyWorkspace(previous.Device, previous.Mode) is not null)
        {
            ReportDisplayError("ModeError");
            return;
        }
        _undo = null;
        RefreshDisplays();
        StatusText.Text = T("Reverted");
    }

    private void SaveWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedDisplay is not { } display || DisplayRotation.GetCurrent(display.DeviceName) is not { } mode)
        { WorkspaceStatus.Text = T("NoDisplay"); return; }
        var name = WorkspaceNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) { WorkspaceStatus.Text = T("EnterName"); WorkspaceNameBox.Focus(); return; }
        var profile = new WorkspaceProfile
        {
            Name = name, DeviceName = display.DeviceName, DeviceLabel = display.Label,
            Orientation = mode.Orientation, Width = mode.Width, Height = mode.Height,
            X = mode.X, Y = mode.Y, Frequency = mode.Frequency, SavedAt = DateTime.Now
        };
        var previous = _preferences.Workspaces;
        _preferences.Workspaces = previous.Where(p => p.DeviceName != profile.DeviceName || !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Prepend(profile).ToList();
        if (!TrySavePreferences())
        {
            _preferences.Workspaces = previous;
            WorkspaceStatus.Text = T("LocalSaveError");
            return;
        }
        RefreshWorkspaces();
        RebuildTrayMenu();
        WorkspaceList.SelectedItem = profile;
        WorkspaceStatus.Text = $"{T("Saved")} · {name}";
    }

    private void RefreshWorkspaces()
    {
        var selected = WorkspaceList.SelectedItem as WorkspaceProfile;
        _initializing = true;
        WorkspaceList.ItemsSource = null;
        WorkspaceList.ItemsSource = _preferences.Workspaces.OrderByDescending(p => p.SavedAt).ToList();
        WorkspaceList.SelectedItem = _preferences.Workspaces.FirstOrDefault(p => selected is not null && p.Name == selected.Name && p.DeviceName == selected.DeviceName);
        _initializing = false;
        WorkspaceCount.Text = _preferences.Workspaces.Count.ToString();
        WorkspaceEmpty.Visibility = _preferences.Workspaces.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (WorkspaceList.SelectedItem is WorkspaceProfile) UpdateWorkspaceSelection();
        else
        {
            WorkspaceDetails.Text = _preferences.Workspaces.Count == 0 ? "" : T("PickProfile");
            ApplyWorkspaceButton.IsEnabled = false; DeleteWorkspaceButton.IsEnabled = false;
        }
    }

    private void UpdateWorkspaceSelection()
    {
        if (WorkspaceList.SelectedItem is not WorkspaceProfile profile) return;
        WorkspaceDetails.Text = $"{profile.DeviceLabel} · {profile.Description} · {profile.SavedAt:g}";
        ApplyWorkspaceButton.IsEnabled = Forms.Screen.AllScreens.Any(s => s.DeviceName == profile.DeviceName);
        DeleteWorkspaceButton.IsEnabled = true;
    }

    private void ApplyWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (WorkspaceList.SelectedItem is WorkspaceProfile profile) PreviewDisplayProfile(profile);
    }

    private void ApplyProfile(WorkspaceProfile profile)
    {
        if (_layoutRollback is not null) return;
        if (!Forms.Screen.AllScreens.Any(s => s.DeviceName == profile.DeviceName)) { WorkspaceStatus.Text = T("NoDisplay"); ReportDisplayError("NoDisplay"); return; }
        var previous = DisplayRotation.GetCurrent(profile.DeviceName);
        var snapshot = new DisplayModeSnapshot(profile.Orientation, profile.Width, profile.Height, profile.X, profile.Y, profile.Frequency);
        var error = DisplayRotation.ApplyWorkspace(profile.DeviceName, snapshot);
        if (error is not null) { WorkspaceStatus.Text = T("ModeError"); ReportDisplayError("ModeError"); return; }
        if (previous is { } mode) _undo = (profile.DeviceName, mode);
        RefreshDisplays();
        WorkspaceStatus.Text = $"{T("Applied")} · {profile.Name}";
        StatusText.Text = WorkspaceStatus.Text;
    }

    private void DeleteWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (WorkspaceList.SelectedItem is not WorkspaceProfile profile) return;
        var previous = _preferences.Workspaces;
        _preferences.Workspaces = previous.Where(item => !ReferenceEquals(item, profile)).ToList();
        if (!TrySavePreferences())
        {
            _preferences.Workspaces = previous;
            WorkspaceStatus.Text = T("LocalSaveError");
            return;
        }
        RefreshWorkspaces();
        RebuildTrayMenu();
        WorkspaceStatus.Text = T("Deleted");
    }

    private void RefreshVolume() => RenderVolume(WindowsVolume.ReadState());

    private void RenderVolume(WindowsVolume.AudioState? state)
    {
        AudioUndoButton.IsEnabled = state.HasValue && _audioUndo.HasValue;
        VolumeSlider.IsEnabled = MuteButton.IsEnabled = AudioStepControls.IsEnabled = state.HasValue;
        if (state is not { } current)
        {
            VolumePercent.Text = "—";
            AudioStateLabel.Text = T("Unavailable");
            return;
        }

        _updatingVolume = true;
        VolumeSlider.Value = current.Percent;
        VolumePercent.Text = $"{current.Percent}%";
        AudioStateLabel.Text = T(current.Muted ? "MutedBadge" : "Sound");
        MuteButton.Content = T(current.Muted ? "Unmute" : "Mute");
        _updatingVolume = false;
    }

    private void AdjustVolume(int delta)
    {
        if (WindowsVolume.AdjustLevel(delta) is not { } change)
        {
            AudioMessage.Text = T("Unavailable");
            return;
        }
        if (change.Before == change.After) return;
        _audioUndo = change.Before;
        AudioMessage.Text = "";
        if (AudioPage.IsVisible) RenderVolume(change.After);
        ShowVolumeOverlay(change.After);
    }

    private void ToggleMute()
    {
        if (WindowsVolume.ReadState() is { } current)
            ChangeAudioState(current with { Muted = !current.Muted });
        else AudioMessage.Text = T("Unavailable");
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolume || !_volumeTimer.IsEnabled) return;
        var percent = (int)Math.Round(e.NewValue);
        var before = _sliderStart ?? WindowsVolume.ReadState();
        if (!WindowsVolume.SetLevel(percent / 100f))
        {
            AudioMessage.Text = T("Unavailable");
            RefreshVolume();
            return;
        }
        if (before is { } state && state.Percent != percent)
        {
            _audioUndo = state;
            AudioUndoButton.IsEnabled = true;
        }
        VolumePercent.Text = $"{percent}%";
    }

    private void HotkeyPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || sender is not ComboBox picker || picker.SelectedItem is not HotkeyOption selected) return;
        var others = new[] { RotateKeyPicker, VolumeDownKeyPicker, VolumeUpKeyPicker }.Where(p => !ReferenceEquals(p, picker));
        if (others.Any(p => p.SelectedItem is HotkeyOption other && other.VirtualKey == selected.VirtualKey))
        {
            HotkeyStatus.Text = T("Duplicate");
            _initializing = true;
            picker.SelectedItem = ReferenceEquals(picker, RotateKeyPicker) ? FindKey(_preferences.RotateKey)
                : ReferenceEquals(picker, VolumeDownKeyPicker) ? FindKey(_preferences.VolumeDownKey)
                : FindKey(_preferences.VolumeUpKey);
            _initializing = false;
            return;
        }
        if (ReferenceEquals(picker, RotateKeyPicker)) _preferences.RotateKey = selected.VirtualKey;
        else if (ReferenceEquals(picker, VolumeDownKeyPicker)) _preferences.VolumeDownKey = selected.VirtualKey;
        else if (ReferenceEquals(picker, VolumeUpKeyPicker)) _preferences.VolumeUpKey = selected.VirtualKey;
        TrySavePreferences(); RegisterHotkeys();
    }

    private void HotkeyEnabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _preferences.RotateHotkeyEnabled = RotateHotkeyCheck.IsChecked == true;
        _preferences.VolumeHotkeysEnabled = VolumeHotkeysCheck.IsChecked == true;
        TrySavePreferences(); RegisterHotkeys();
    }

    private void StartupCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing || StartupCheck.IsChecked is not bool enabled) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                ?? Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled)
            {
                var executable = Environment.ProcessPath;
                if (Path.GetFileNameWithoutExtension(executable)?.Equals("dotnet", StringComparison.OrdinalIgnoreCase) == true)
                    executable = Path.Combine(AppContext.BaseDirectory, "EnigmaControl.exe");
                if (executable is null || !File.Exists(executable)) throw new FileNotFoundException();
                key.SetValue(RunName, $"\"{executable}\" --background");
            }
            else key.DeleteValue(RunName, false);
            StartupStatus.Text = T(enabled ? "Ready" : "Off");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _initializing = true;
            StartupCheck.IsChecked = !enabled;
            _initializing = false;
            StartupStatus.Text = T("StartupError");
        }
    }

    private bool TrySavePreferences()
    {
        var saved = _preferencesStore.TrySave(_preferences);
        var recovered = saved && _preferencesLoadStatus != PreferencesStore.LoadStatus.Normal;
        if (saved) _preferencesLoadStatus = PreferencesStore.LoadStatus.Normal;
        if (_preferenceSaveFailed != !saved || recovered)
        {
            _preferenceSaveFailed = !saved;
            UpdatePreferenceNotice(notifyTray: !saved);
        }
        return saved;
    }

    private void UpdatePreferenceNotice(bool notifyTray = false)
    {
        var key = _preferenceSaveFailed ? "PreferenceSaveError" : _preferencesLoadStatus switch
        {
            PreferencesStore.LoadStatus.Recovered => "PreferencesRecovered",
            PreferencesStore.LoadStatus.Damaged => "PreferencesDamaged",
            PreferencesStore.LoadStatus.Unreadable => "PreferencesUnreadable",
            _ => null
        };
        PreferenceNotice.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
        if (key is null) return;
        PreferenceNoticeText.Text = T(key);
        if (notifyTray && !IsVisible)
            _tray.ShowBalloonTip(5000, "Enigma Control", PreferenceNoticeText.Text, Forms.ToolTipIcon.Warning);
    }

    private static HotkeyOption? FindKey(uint key) => KeyOptions.FirstOrDefault(x => x.VirtualKey == key) ?? KeyOptions.FirstOrDefault();

    private void Navigate(FrameworkElement page, System.Windows.Controls.RadioButton nav)
    {
        if (!ReferenceEquals(_currentPage, page))
        {
            if (_currentPage is not null) _currentPage.Visibility = Visibility.Collapsed;
            if (ReferenceEquals(_currentPage, SnapPage)) SnapPlayer.Pause();
            _currentPage = page;
            page.Visibility = Visibility.Visible;
            nav.IsChecked = true;
            AnimatePage(page);
        }
        if (ReferenceEquals(page, WorkspacesPage)) RefreshWorkspaces();
        if (ReferenceEquals(page, ScenariosPage)) RefreshScenarios();
        if (ReferenceEquals(page, AudioPage)) { RefreshVolume(); RefreshAppMixer(); }
        if (ReferenceEquals(page, SnapPage)) { RefreshCaptureTargets(); UpdateSnapPreview(); }
        if (ReferenceEquals(page, RecorderPage)) RefreshRecordingOptions();
        if (ReferenceEquals(page, ClipPage)) { RefreshShelves(); RefreshClips(); }
    }

    private void NavSnap_Click(object sender, RoutedEventArgs e) => Navigate(SnapPage, NavSnap);
    private void NavClip_Click(object sender, RoutedEventArgs e) => Navigate(ClipPage, NavClip);

    private void NavSound_Click(object sender, RoutedEventArgs e) => Navigate(AudioPage, NavSound);
    private void NavOverview_Click(object sender, RoutedEventArgs e) => Navigate(OverviewPage, NavOverview);
    private void NavWorkspaces_Click(object sender, RoutedEventArgs e) => Navigate(WorkspacesPage, NavWorkspaces);
    private void NavHotkeys_Click(object sender, RoutedEventArgs e) => Navigate(HotkeysPage, NavHotkeys);
    private void NavSettings_Click(object sender, RoutedEventArgs e) => Navigate(SettingsPage, NavSettings);
    private void NavAbout_Click(object sender, RoutedEventArgs e) => Navigate(AboutPage, NavAbout);
    private void DisplayPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _mapSelection = SelectedDisplay?.DeviceName;
        MonitorEditor.Select(_mapSelection);
        UpdateDisplayInfo(rememberSelection: true);
        UpdateLayoutControls();
        RefreshWorkspaces();
        if (ScenariosPage.IsVisible) RefreshScenarios();
    }
    private void ApplyOrientation_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var orientation))
            PreviewOrientation(orientation);
    }
    private void VolumeDown_Click(object sender, RoutedEventArgs e) => AdjustVolume(-1);
    private void VolumeUp_Click(object sender, RoutedEventArgs e) => AdjustVolume(1);
    private void Mute_Click(object sender, RoutedEventArgs e) => ToggleMute();
    private void WorkspaceList_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (!_initializing) UpdateWorkspaceSelection(); }
    private void GoToSaveWorkspace_Click(object sender, RoutedEventArgs e) { Navigate(WorkspacesPage, NavWorkspaces); WorkspaceNameBox.Text = SelectedDisplay is null ? T("ProfileName") : $"{SelectedDisplay.DeviceName} · {OrientationLabel.Text}"; WorkspaceNameBox.Focus(); WorkspaceNameBox.SelectAll(); }
    private sealed record Choice(string Value, string Label);

    private void Language_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || LanguagePicker.SelectedItem is not Choice choice) return;
        _preferences.Language = choice.Value;
        UiLanguage.Select(choice.Value);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(UiLanguage.Current);
        TrySavePreferences();
        RebuildTrayMenu();
        RefreshDisplays();
        RegisterHotkeys();
        RefreshAudioScenes();
        RefreshSnapChoices();
        RefreshRecordingOptions();
        RefreshOcrLanguage();
        RefreshCaptures();
        LoadToolkitKeys();
        RefreshShelves();
        RefreshClips();
        RefreshWorkspaces();
        RefreshVolume();
        RefreshGuide();
        StatusText.Text = WorkspaceStatus.Text = "";
        UpdatePreferenceNotice();
    }

    private void DisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(() =>
        {
            RefreshDisplays();
            RefreshWorkspaces();
            EvaluateRules();
            if (ScenariosPage.IsVisible) RefreshRuleView();
            if (RecorderPage.IsVisible) RefreshRecordingTargets();
        });

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshDisplays();
    private void ToggleOrientation_Click(object sender, RoutedEventArgs e) => PreviewOrientation();
    private void WorkspaceDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ApplyWorkspaceButton.IsEnabled &&
            System.Windows.Controls.ItemsControl.ContainerFromElement(WorkspaceList, e.OriginalSource as DependencyObject) is System.Windows.Controls.ListBoxItem)
            ApplyWorkspace_Click(sender, e);
    }

    private void VolumePreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && int.TryParse(tag, out var percent) &&
            WindowsVolume.ReadState() is { } current)
            ChangeAudioState(current with { Percent = percent });
    }

    private void OpenMixer_Click(object sender, RoutedEventArgs e) => OpenAppMixer();

    private void OpenDisplaySettings_Click(object sender, RoutedEventArgs e) => OpenSettings("ms-settings:display");
    private void OpenSoundSettings_Click(object sender, RoutedEventArgs e) => OpenSettings("ms-settings:sound");
    private static void OpenSettings(string uri) { try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); } catch { } }
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseToTray_Click(object sender, RoutedEventArgs e) { Hide(); CancelIntro(); }
    internal void ShowFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        TryPlayStartupIntro();
    }
    private void OpenHub_Click(object sender, RoutedEventArgs e)
    {
        try { HubLink.Open("updates"); }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            System.Windows.MessageBox.Show(this, error.Message, "Enigma Hub", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ExitApplication_Click(object sender, RoutedEventArgs e) => ExitApplication();
    private void ExitApplication() { _allowClose = true; Close(); }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose) { e.Cancel = true; Hide(); CancelIntro(); return; }
        if (_recorder is not null)
        {
            e.Cancel = true;
            _exitAfterRecording = true;
            Dispatcher.BeginInvoke(async () => await StopRecordingAsync());
            return;
        }
        CancelIntro();
        _ruleTimer.Stop();
        ClosePinnedSnaps();
        CloseOverlays();
        FinishLayout(false);
        RestoreAutomaticScenario();
        _volumeTimer.Stop();
        _overlayTimer.Stop();
        _volumeOverlay?.Close();
        SystemEvents.DisplaySettingsChanged -= DisplaySettingsChanged;
        if (_source is not null)
        {
            CloseClip(_source.Handle);
            CloseSnap(_source.Handle);
            UnregisterHotKey(_source.Handle, RotateHotkeyId);
            UnregisterHotKey(_source.Handle, VolumeDownHotkeyId);
            UnregisterHotKey(_source.Handle, VolumeUpHotkeyId);
            UnregisterHotKey(_source.Handle, ScenarioHotkey);
            UnregisterHotKey(_source.Handle, OverlayHotkey);
            UnregisterHotKey(_source.Handle, ScreenOcrHotkey);
            _source.RemoveHook(HotkeyWndProc);
        }
        _tray.Visible = false; _tray.Dispose(); _appIcon.Dispose();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
