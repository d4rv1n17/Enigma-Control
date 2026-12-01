using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace EnigmaControl;

public partial class SnapPickerToolbar : System.Windows.Controls.UserControl
{
    private sealed record Tile(string Label, string Key, Geometry Icon);

    public SnapPickerToolbar()
    {
        InitializeComponent();
        SetTile(AreaButton, "CaptureArea", "1", "M 0,5 V 0 H 5 M 12,0 H 17 V 5 M 17,10 V 15 H 12 M 5,15 H 0 V 10 M 6,7.5 H 11 M 8.5,5 V 10");
        SetTile(WindowButton, "PickerWindow", "2", "M 0,2 H 17 V 15 H 0 Z M 0,6 H 17 M 3,4 H 4 M 6,4 H 7");
        SetTile(MonitorButton, "PickerOneMonitor", "3", "M 0,1 H 17 V 11 H 0 Z M 8.5,11 V 15 M 4,15 H 13");
        SetTile(AllButton, "CaptureAllDisplays", "4", "M 0,1 H 10 V 9 H 0 Z M 12,4 H 22 V 12 H 12 Z M 5,9 V 12 M 2,12 H 8 M 17,12 V 15 M 14,15 H 20");
    }

    private static void SetTile(ToggleButton button, string key, string gesture, string icon)
    {
        var label = UiLanguage.T(key);
        var geometry = Geometry.Parse(icon);
        geometry.Freeze();
        button.Content = new Tile(label, string.Format(UiLanguage.T("PickerKeyLabel"), gesture), geometry);
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAcceleratorKey(button, gesture);
    }
}
