using System.Globalization;
using System.Windows;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace EnigmaControl;

public partial class MainWindow
{
    private sealed record PaletteCommand(string Label, string Group, Action Run);
    private List<PaletteCommand> _paletteCommands = [];
    private IInputElement? _previousPaletteFocus;

    private void OpenPalette_Click(object sender, RoutedEventArgs e) => OpenPalette();

    private void OpenPalette()
    {
        if (IntroOverlay.IsVisible || CommandOverlay.IsVisible) return;
        _previousPaletteFocus = Keyboard.FocusedElement;
        _paletteCommands =
        [
            new(T("HomeTitle"), T("NavigationSection"), () => Navigate(HomePage, NavHome)),
            new(T("Displays"), T("NavigationSection"), () => Navigate(OverviewPage, NavOverview)),
            new(T("SoundPageTitle"), T("NavigationSection"), () => Navigate(AudioPage, NavSound)),
            new(T("SnapNav"), T("NavigationSection"), () => Navigate(SnapPage, NavSnap)),
            new(T("RecorderTitle"), T("NavigationSection"), OpenRecorder),
            new(T("QuickCapture"), "Enigma Snap", () => _ = TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Clipboard)),
            new(T("ScreenOcr"), "Enigma Snap", () => _ = TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Text)),
            new(T("OverlayTitle"), T("NavigationSection"), ToggleOverlay),
            new(T("ClipNav"), T("NavigationSection"), () => Navigate(ClipPage, NavClip)),
            new(T("ClipQuick"), "Enigma Clip", () => ShowQuickClip(IntPtr.Zero)),
            new(T("Profiles"), T("NavigationSection"), () => Navigate(WorkspacesPage, NavWorkspaces)),
            new(T("ScenariosNav"), T("NavigationSection"), OpenScenarios),
            new(T("RulesTitle"), T("ScenariosNav"), OpenRules),
            new(T("SnapHistory"), "Enigma Snap", () => { Navigate(SnapPage, NavSnap); JumpToSection(SnapHistoryHeading); }),
            new(T("ClipShelves"), "Enigma Clip", () => { Navigate(ClipPage, NavClip); JumpToSection(ClipShelvesHeading); }),
            new(T("ClipPrivacyTitle"), "Enigma Clip", () => { Navigate(ClipPage, NavClip); JumpToSection(ClipPrivacyHeading); }),
            new(T("CapturePin"), "Enigma Snap", () => _ = TakeSnapshotAsync(IntPtr.Zero, output: SnapOutput.Pin)),
            new(T("Shortcuts"), T("NavigationSection"), () => Navigate(HotkeysPage, NavHotkeys)),
            new(T("Settings"), T("NavigationSection"), () => Navigate(SettingsPage, NavSettings)),
            new(T("AboutTitle"), T("NavigationSection"), () => Navigate(AboutPage, NavAbout)),
            new(T("GuideTitle"), T("AboutTitle"), StartGuide),
            new(T("Rotate"), T("Displays"), () => { Navigate(OverviewPage, NavOverview); PreviewOrientation(); }),
            new(T("MixerTitle"), T("SoundPageTitle"), OpenAppMixer),
            new(T("WindowsDisplay"), T("Displays"), () => OpenSettings("ms-settings:display")),
            new(T("WindowsSound"), T("SoundPageTitle"), () => OpenSettings("ms-settings:sound")),
            new(T("MuteSwitch"), T("SoundPageTitle"), ToggleMute),
            new(T("ExportProfiles"), T("Profiles"), ExportProfiles),
            new(T("ImportProfiles"), T("Profiles"), ImportProfiles)
        ];
        foreach (var profile in _preferences.Arrangements)
            _paletteCommands.Add(new(profile.Name, T("LayoutProfilesTitle"), () => PreviewArrangement(profile.Screens)));
        foreach (var profile in _preferences.Workspaces)
            _paletteCommands.Add(new(profile.Name, T("OrientationProfilesTitle"), () => PreviewDisplayProfile(profile)));
        foreach (var scene in _preferences.AudioScenes)
            _paletteCommands.Add(new(scene.Label, T("AudioScenes"), () => ApplyAudioScene(scene)));
        foreach (var scenario in _preferences.Scenarios)
            _paletteCommands.Add(new(scenario.Name, T("Scenarios"), () => RunScenario(scenario)));

        PageShell.IsEnabled = false;
        CommandOverlay.Visibility = Visibility.Visible;
        CommandQuery.Clear();
        FilterCommands();
        AnimatePage(CommandPanel);
        CommandQuery.Focus();
    }

    private void FilterCommands()
    {
        var words = CommandQuery.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var comparison = CultureInfo.GetCultureInfo(UiLanguage.Current).CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;
        CommandResults.ItemsSource = _paletteCommands.Where(command =>
            words.All(word => comparison.IndexOf($"{command.Label} {command.Group}", word, options) >= 0)).ToArray();
        CommandResults.SelectedIndex = CommandResults.Items.Count == 0 ? -1 : 0;
        CommandEmpty.Visibility = CommandResults.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CommandQuery_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (CommandOverlay?.IsVisible == true) FilterCommands();
    }

    private void ClosePalette_Click(object sender, RoutedEventArgs e) => ClosePalette();

    private void CommandOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, CommandOverlay)) return;
        ClosePalette();
        e.Handled = true;
    }

    private void ClosePalette()
    {
        CommandOverlay.Visibility = Visibility.Collapsed;
        PageShell.IsEnabled = true;
        if (_previousPaletteFocus is UIElement { IsVisible: true, IsEnabled: true } previous)
            Keyboard.Focus(previous);
        _previousPaletteFocus = null;
    }

    private void RunPaletteCommand()
    {
        if (CommandResults.SelectedItem is not PaletteCommand command) return;
        ClosePalette();
        command.Run();
    }

    private void CommandList_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            System.Windows.Controls.ItemsControl.ContainerFromElement(CommandResults, source) is System.Windows.Controls.ListBoxItem)
            RunPaletteCommand();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !IntroOverlay.IsVisible)
        {
            if (CommandOverlay.IsVisible) ClosePalette();
            else OpenPalette();
            e.Handled = true;
            return;
        }
        if (!CommandOverlay.IsVisible) return;
        if (e.Key == Key.Escape) ClosePalette();
        else if (e.Key == Key.Enter) RunPaletteCommand();
        else if (e.Key is Key.Up or Key.Down && CommandResults.Items.Count > 0)
        {
            var index = CommandResults.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
            CommandResults.SelectedIndex = Math.Clamp(index, 0, CommandResults.Items.Count - 1);
            CommandResults.ScrollIntoView(CommandResults.SelectedItem);
        }
        else return;
        e.Handled = true;
    }
}
