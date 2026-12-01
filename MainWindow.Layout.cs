using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using ScreenLayout = EnigmaControl.DisplayRotation.ScreenLayout;

namespace EnigmaControl;

public partial class MainWindow
{
    private ScreenLayout[] _layoutBaseline = [];
    private ScreenLayout[]? _layoutRollback;
    private ScreenLayout[]? _lastConfirmedLayout;
    private readonly DispatcherTimer _layoutTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _layoutDeadline;
    private string? _mapSelection;
    private (string Device, int Orientation)? _modeSource;
    private bool _updatingModePicker;
    private bool LayoutDirty => !DisplayRotation.Normalize(MonitorEditor.Screens).SequenceEqual(_layoutBaseline);

    private void InitializeLayoutEditor()
    {
        MonitorEditor.Selected += device =>
        {
            _mapSelection = device;
            if (DisplayPicker.Items.Cast<DisplayItem>().FirstOrDefault(item => item.DeviceName == device) is { } item)
                DisplayPicker.SelectedItem = item;
            UpdateLayoutControls();
        };
        MonitorEditor.Edited += UpdateLayoutControls;
        _layoutTimer.Tick += (_, _) => UpdateLayoutCountdown();
        RefreshLayoutProfiles();
    }

    private void SyncMonitorEditor()
    {
        var live = DisplayRotation.ReadLayout();
        if (MonitorEditor.Busy || _layoutRollback is not null) return;
        if (live.SequenceEqual(_layoutBaseline) && LayoutDirty)
        {
            MonitorEditor.Select(_mapSelection);
            UpdateLayoutControls();
            return;
        }

        _layoutBaseline = live;
        var selected = live.FirstOrDefault(screen => screen.Device == _mapSelection)
            ?? live.FirstOrDefault(screen => screen.Device == SelectedDisplay?.DeviceName)
            ?? live.FirstOrDefault();
        _mapSelection = selected?.Device;
        MonitorEditor.ShowLayout(live, _mapSelection);
        UpdateLayoutControls();
    }

    private void UpdateLayoutControls()
    {
        var screen = MonitorEditor.Screens.FirstOrDefault(item => item.Device == _mapSelection);
        var canMove = screen is not null && _layoutRollback is null;
        PlacementButtons.IsEnabled = screen is { Primary: false } && canMove;
        MakePrimaryButton.IsEnabled = screen is { Primary: false } && canMove;
        MakePrimaryButton.Content = T(screen?.Primary == true ? "Primary" : "MakePrimary");
        XPosition.IsEnabled = YPosition.IsEnabled = CoordinateButton.IsEnabled = canMove;
        XPosition.Text = screen?.Mode.X.ToString() ?? "";
        YPosition.Text = screen?.Mode.Y.ToString() ?? "";
        SyncModePicker(screen);
        if (screen is not null)
        {
            OrientationLabel.Text = $"{T(screen.Mode.Orientation % 2 == 0 ? "Landscape" : "Portrait")} · {screen.Mode.Orientation * 90}°";
            ResolutionLabel.Text = $"{screen.Mode.Width} × {screen.Mode.Height} · {screen.Mode.Frequency} Hz";
            foreach (var button in OrientationButtons.Children.OfType<System.Windows.Controls.Button>())
            {
                var active = Equals(button.Tag, screen.Mode.Orientation.ToString());
                button.Foreground = (System.Windows.Media.Brush)FindResource(active ? "AccentBrush" : "TextBrush");
                button.BorderBrush = (System.Windows.Media.Brush)FindResource(active ? "AccentBrush" : "LineBrush");
            }
        }
        OrientationButtons.IsEnabled = QuickRotate.IsEnabled = canMove;
        var dirty = LayoutDirty;
        var valid = MonitorMap.IsConnected(MonitorEditor.Screens);
        ApplyLayoutButton.IsEnabled = dirty && valid && _layoutRollback is null;
        ResetLayoutButton.IsEnabled = dirty && _layoutRollback is null;
        UndoLayoutButton.IsEnabled = _lastConfirmedLayout is not null && _layoutRollback is null;
        LayoutCount.Text = $"{MonitorEditor.Screens.Count} · {T("Displays")}";
        LayoutStatus.Text = _layoutRollback is not null ? "" :
            dirty ? T(valid ? "PendingLayout" : "InvalidLayout") : "";
        LayoutConfirmation.Visibility = _layoutRollback is null ? Visibility.Collapsed : Visibility.Visible;
        MonitorEditor.IsEnabled = _layoutRollback is null;
    }

    private sealed record ModeChoice(DisplayModeSnapshot Mode)
    {
        public string Label => $"{Mode.Width} × {Mode.Height}   ·   {Mode.Frequency} Hz";
    }

    private void SyncModePicker(ScreenLayout? screen)
    {
        _updatingModePicker = true;
        try
        {
            ModePicker.IsEnabled = screen is not null && _layoutRollback is null;
            (string Device, int Orientation)? source = screen is null ? null : (screen.Device, screen.Mode.Orientation);
            if (_modeSource != source)
            {
                _modeSource = source;
                ModePicker.ItemsSource = screen is null ? null :
                    DisplayRotation.AvailableModes(screen.Device, screen.Mode.Orientation).Select(mode => new ModeChoice(mode)).ToArray();
            }
            ModePicker.SelectedItem = screen is null ? null : ModePicker.Items.Cast<ModeChoice>()
                .FirstOrDefault(choice => choice.Mode == (screen.Mode with { X = 0, Y = 0 }));
        }
        finally { _updatingModePicker = false; }
    }

    private void ModePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingModePicker || _layoutRollback is not null || ModePicker.SelectedItem is not ModeChoice choice) return;
        var screen = MonitorEditor.Screens.FirstOrDefault(item => item.Device == _mapSelection);
        if (screen is null) return;
        PreviewMode(screen, choice.Mode);
    }

    private void PreviewMode(ScreenLayout screen, DisplayModeSnapshot mode)
    {
        var x = screen.Mode.X;
        var y = screen.Mode.Y;
        var neighbors = MonitorEditor.Screens.Where(item => item.Device != screen.Device).ToArray();
        if (neighbors.Any(item => screen.Bounds.Right == item.Bounds.Left && screen.Bounds.Top < item.Bounds.Bottom && item.Bounds.Top < screen.Bounds.Bottom))
            x += (int)screen.Mode.Width - (int)mode.Width;
        if (neighbors.Any(item => screen.Bounds.Bottom == item.Bounds.Top && screen.Bounds.Left < item.Bounds.Right && item.Bounds.Left < screen.Bounds.Right))
            y += (int)screen.Mode.Height - (int)mode.Height;
        if (screen.Primary)
        {
            // Keep adjacent screens attached when the primary display grows or shrinks.
            var deltaX = (int)mode.Width - (int)screen.Mode.Width;
            var deltaY = (int)mode.Height - (int)screen.Mode.Height;
            var updated = MonitorEditor.Screens.Select(item =>
            {
                if (item.Device == screen.Device) return item with { Mode = mode with { X = screen.Mode.X, Y = screen.Mode.Y } };
                return item with { Mode = item.Mode with
                {
                    X = item.Mode.X + (item.Bounds.Left >= screen.Bounds.Right ? deltaX : 0),
                    Y = item.Mode.Y + (item.Bounds.Top >= screen.Bounds.Bottom ? deltaY : 0)
                }};
            }).ToArray();
            MonitorEditor.ShowLayout(updated, _mapSelection);
            UpdateLayoutControls();
            return;
        }
        MonitorEditor.SetMode(screen, mode with { X = x, Y = y });
    }

    private void PreviewOrientation(int? orientation = null)
    {
        var screen = MonitorEditor.Screens.FirstOrDefault(item => item.Device == _mapSelection);
        if (screen is null || _layoutRollback is not null) return;
        var target = orientation ?? (screen.Mode.Orientation % 2 == 0 ? 1 : 0);
        if (target == screen.Mode.Orientation) return;
        var mode = DisplayRotation.WithOrientation(screen.Mode, target);
        if (!screen.Primary && DisplayRotation.WithRememberedPosition(screen.Device, mode) is { } remembered)
        {
            var candidate = MonitorEditor.Screens.Select(item => item.Device == screen.Device ? item with { Mode = remembered } : item).ToArray();
            if (MonitorMap.IsConnected(candidate))
            {
                MonitorEditor.SetMode(screen, remembered);
                return;
            }
        }
        PreviewMode(screen, mode);
    }

    private void MakePrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_mapSelection is null || _layoutRollback is not null) return;
        var screens = MonitorEditor.Screens.Select(screen => screen with { Primary = screen.Device == _mapSelection }).ToArray();
        if (!screens.Any(screen => screen.Primary)) return;
        MonitorEditor.ShowLayout(DisplayRotation.Normalize(screens), _mapSelection);
        UpdateLayoutControls();
    }

    private void SetCoordinates_Click(object sender, RoutedEventArgs e)
    {
        var screen = MonitorEditor.Screens.FirstOrDefault(item => item.Device == _mapSelection);
        if (screen is null) return;
        if (int.TryParse(XPosition.Text, out var x) && int.TryParse(YPosition.Text, out var y) &&
            Math.Abs((long)x) <= 100000 && Math.Abs((long)y) <= 100000)
            MonitorEditor.Move(screen, x, y, false);
        else LayoutStatus.Text = T("InvalidCoordinates");
    }

    private void PlaceScreen_Click(object sender, RoutedEventArgs e)
    {
        var main = MonitorEditor.Screens.FirstOrDefault(screen => screen.Primary);
        var screen = MonitorEditor.Screens.FirstOrDefault(item => item.Device == _mapSelection && !item.Primary);
        if (main is null || screen is null || sender is not System.Windows.Controls.Button { Tag: string direction }) return;
        var positions = main.Bounds;
        var centerX = positions.Left + (positions.Width - (int)screen.Mode.Width) / 2;
        var centerY = positions.Top + (positions.Height - (int)screen.Mode.Height) / 2;
        var (x, y) = direction switch
        {
            "left" => (positions.Left - (int)screen.Mode.Width, positions.Top),
            "right" => (positions.Right, positions.Top),
            "up" => (positions.Left, positions.Top - (int)screen.Mode.Height),
            "leftCenter" => (positions.Left - (int)screen.Mode.Width, centerY),
            "rightCenter" => (positions.Right, centerY),
            _ => (positions.Left, positions.Bottom)
        };
        MonitorEditor.Move(screen, x, y, false);
    }

    private void ResetLayout_Click(object sender, RoutedEventArgs e)
    {
        MonitorEditor.ShowLayout(_layoutBaseline, _mapSelection);
        UpdateLayoutControls();
    }

    private void ApplyLayout_Click(object sender, RoutedEventArgs e) => TryApplyLayout();

    private bool TryApplyLayout()
    {
        var proposed = MonitorEditor.Screens.ToArray();
        if (!LayoutDirty || _layoutRollback is not null || !MonitorMap.IsConnected(proposed)) return false;
        if (!DisplayRotation.ReadLayout().SequenceEqual(_layoutBaseline))
        {
            SyncMonitorEditor();
            LayoutStatus.Text = T("LayoutChanged");
            return false;
        }

        var result = DisplayRotation.ApplyLayoutModes(proposed);
        if (result != 0)
        {
            LayoutStatus.Text = $"{T("ModeError")} ({result})";
            return false;
        }

        _layoutRollback = _layoutBaseline;
        _layoutDeadline = DateTime.UtcNow.AddSeconds(15);
        UpdateLayoutControls();
        UpdateLayoutCountdown();
        LayoutConfirmation.BringIntoView();
        _layoutTimer.Start();
        return true;
    }

    private void UpdateLayoutCountdown()
    {
        var remaining = Math.Ceiling((_layoutDeadline - DateTime.UtcNow).TotalSeconds);
        if (remaining <= 0) FinishLayout(false);
        else ConfirmationTimer.Text = $"{T("KeepPrompt")} · {remaining:0} s";
    }

    private void FinishLayout(bool keep)
    {
        _layoutTimer.Stop();
        if (_layoutRollback is not { } previous) return;
        _layoutRollback = null;
        var scenario = _pendingScenario;
        _pendingScenario = null;
        var scenarioFailed = keep && scenario is not null && !ApplyScenarioSettings(scenario);
        if (scenarioFailed) keep = false;
        var result = 0;
        if (!keep) result = DisplayRotation.ApplyLayoutModes(previous);
        var live = DisplayRotation.ReadLayout();
        if (keep)
        {
            _lastConfirmedLayout = previous;
            DisplayRotation.RememberLayout(previous);
            DisplayRotation.RememberLayout(live);
        }
        _layoutBaseline = live;
        MonitorEditor.ShowLayout(live, _mapSelection);
        UpdateLayoutControls();
        LayoutStatus.Text = result != 0 ? $"{T("ModeError")} ({result})" : scenarioFailed ? T("ScenarioApplyFailed") : T(keep ? "Applied" : "Reverted");
    }

    private void KeepLayout_Click(object sender, RoutedEventArgs e) => FinishLayout(true);
    private void RevertLayout_Click(object sender, RoutedEventArgs e) => FinishLayout(false);

    private void UndoLayout_Click(object sender, RoutedEventArgs e)
    {
        if (_lastConfirmedLayout is { } previous) PreviewArrangement(previous);
    }

    private void RefreshLayoutProfiles()
    {
        var name = (LayoutProfiles.SelectedItem as ArrangementProfile)?.Name;
        LayoutProfiles.ItemsSource = _preferences.Arrangements.ToArray();
        LayoutProfileCount.Text = _preferences.Arrangements.Count.ToString();
        LayoutProfileEmpty.Visibility = _preferences.Arrangements.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LayoutProfiles.SelectedItem = _preferences.Arrangements.FirstOrDefault(profile => profile.Name == name)
            ?? _preferences.Arrangements.FirstOrDefault();
        UpdateLayoutProfileActions();
    }

    private void LayoutProfileSelection_Changed(object sender, SelectionChangedEventArgs e) => UpdateLayoutProfileActions();

    private void UpdateLayoutProfileActions()
    {
        if (LayoutPreviewAction is null || LayoutDeleteAction is null) return;
        LayoutPreviewAction.IsEnabled = LayoutDeleteAction.IsEnabled = LayoutProfiles.SelectedItem is ArrangementProfile;
    }

    private void SaveLayoutProfile_Click(object sender, RoutedEventArgs e)
    {
        var name = LayoutProfileName.Text.Trim();
        if (name.Length == 0)
        {
            ArrangementStatus.Text = T("EnterName");
            LayoutProfileName.Focus();
            return;
        }

        if (_layoutRollback is not null) return;
        var layout = DisplayRotation.Normalize(MonitorEditor.Screens);
        if (layout.Length < 2 || !MonitorMap.IsConnected(layout))
        {
            ArrangementStatus.Text = T("NoArrangement");
            return;
        }
        var profile = new ArrangementProfile(name, layout);
        var previous = _preferences.Arrangements;
        _preferences.Arrangements = previous.Where(item => !item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Prepend(profile).ToList();
        if (!TrySavePreferences())
        {
            _preferences.Arrangements = previous;
            ArrangementStatus.Text = T("LocalSaveError");
            return;
        }
        RefreshLayoutProfiles();
        RebuildTrayMenu();
        LayoutProfiles.SelectedItem = profile;
        ArrangementStatus.Text = T("Saved");
    }

    private void PreviewLayoutProfile_Click(object sender, RoutedEventArgs e)
    {
        if (LayoutProfiles.SelectedItem is ArrangementProfile profile) PreviewArrangement(profile.Screens);
    }

    private void PreviewDisplayProfile(WorkspaceProfile profile)
    {
        if (_layoutRollback is not null) return;
        var live = DisplayRotation.ReadLayout();
        var screen = live.FirstOrDefault(item => item.Device == profile.DeviceName);
        if (screen is null)
        {
            Navigate(WorkspacesPage, NavWorkspaces);
            WorkspaceStatus.Text = T("IncompatibleLayout");
            return;
        }

        _layoutBaseline = live;
        if (DisplayPicker.Items.Cast<DisplayItem>().FirstOrDefault(item => item.DeviceName == screen.Device) is { } item)
            DisplayPicker.SelectedItem = item;
        _mapSelection = screen.Device;
        MonitorEditor.ShowLayout(live, _mapSelection);
        var mode = new DisplayModeSnapshot(profile.Orientation, profile.Width, profile.Height,
            screen.Primary ? 0 : profile.X, screen.Primary ? 0 : profile.Y, profile.Frequency);
        if (screen.Primary) PreviewMode(screen, mode);
        else MonitorEditor.SetMode(screen, mode);
        Navigate(OverviewPage, NavOverview);
        MonitorEditor.BringIntoView();
    }

    private bool PreviewArrangement(ScreenLayout[] savedLayout)
    {
        if (_layoutRollback is not null) return false;
        var live = DisplayRotation.ReadLayout();
        if (live.Length != savedLayout.Length || live.Any(screen => !savedLayout.Any(saved => saved.Device == screen.Device)))
        {
            LayoutStatus.Text = ArrangementStatus.Text = T("IncompatibleLayout");
            return false;
        }

        _layoutBaseline = live;
        var preview = live.Select(screen =>
        {
            var saved = savedLayout.First(item => item.Device == screen.Device);
            return screen with { Mode = saved.Mode, Primary = saved.Primary };
        });
        MonitorEditor.ShowLayout(preview, _mapSelection);
        UpdateLayoutControls();
        Navigate(OverviewPage, NavOverview);
        MonitorEditor.BringIntoView();
        return true;
    }

    private void DeleteLayoutProfile_Click(object sender, RoutedEventArgs e)
    {
        if (LayoutProfiles.SelectedItem is not ArrangementProfile profile) return;
        var previous = _preferences.Arrangements;
        _preferences.Arrangements = previous.Where(item => !ReferenceEquals(item, profile)).ToList();
        if (!TrySavePreferences())
        {
            _preferences.Arrangements = previous;
            ArrangementStatus.Text = T("LocalSaveError");
            return;
        }
        RefreshLayoutProfiles();
        RebuildTrayMenu();
        ArrangementStatus.Text = T("Deleted");
    }

    private async void IdentifyScreens_Click(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        button.IsEnabled = false;
        var overlays = new List<Window>();
        try
        {
            foreach (var (screen, index) in DisplayRotation.ReadLayout().Select((item, index) => (item, index)))
            {
                var text = new TextBlock
                {
                    Text = (index + 1).ToString(), FontSize = 55, FontWeight = FontWeights.SemiBold,
                    Foreground = (System.Windows.Media.Brush)FindResource("AccentBrush"),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var overlay = new Window
                {
                    WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false,
                    ShowInTaskbar = false, Topmost = true, Left = 0, Top = 0, Width = 120, Height = 90,
                    Background = (System.Windows.Media.Brush)FindResource("PanelBrush"),
                    Content = new Grid { Children = { text } }
                };
                overlays.Add(overlay);
                var hwnd = new WindowInteropHelper(overlay).EnsureHandle();
                var width = Math.Clamp(screen.Bounds.Width / 8, 80, 180);
                var height = Math.Clamp(screen.Bounds.Height / 9, 65, 120);
                SetWindowPos(hwnd, new IntPtr(-1), screen.Bounds.Left + (screen.Bounds.Width - width) / 2,
                    screen.Bounds.Top + (screen.Bounds.Height - height) / 2, width, height, 0x0010);
                overlay.Show();
            }
            await Task.Delay(2200);
        }
        finally
        {
            foreach (var overlay in overlays) overlay.Close();
            button.IsEnabled = true;
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
