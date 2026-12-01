namespace EnigmaControl;

internal sealed class ControlPreferences
{
    public string? Language { get; set; }
    public Dictionary<int, int> ToolkitKeys { get; set; } = [];
    public bool ClipEnabled { get; set; }
    public int ClipRetentionDays { get; set; } = 14;
    public string ClipExcludedApps { get; set; } = "";
    public string SnapMode { get; set; } = "Area";
    public bool SnapHotkeyClipboardOnly { get; set; }
    public string? SnapMicrophone { get; set; }
    public string? SnapSystemAudio { get; set; }
    public string? OcrLanguage { get; set; }
    public List<AudioScene> AudioScenes { get; set; } = [];
    public bool ShowVolumeOverlay { get; set; } = true;
    public bool ShowIntro { get; set; } = true;
    public bool WelcomeDismissed { get; set; }
    public bool AnimateInterface { get; set; } = true;
    public bool RotateHotkeyEnabled { get; set; } = true;
    public bool VolumeHotkeysEnabled { get; set; } = true;
    public string? DeviceName { get; set; }
    public uint RotateKey { get; set; } = 0x7B;
    public uint VolumeDownKey { get; set; } = 0x56;
    public uint VolumeUpKey { get; set; } = 0x42;
    public List<WorkspaceProfile> Workspaces { get; set; } = [];
    public List<ArrangementProfile> Arrangements { get; set; } = [];
    public List<DeskScenario> Scenarios { get; set; } = [];
    public Guid? ScenarioHotkeyId { get; set; }
    public List<ScenarioRule> ScenarioRules { get; set; } = [];
    public List<OverlayPlacement> OverlayPlacements { get; set; } = [];
    public List<ClipShelf> ClipShelves { get; set; } = [];
    public RecordingOptions Recording { get; set; } = new();
    public string? RecordingSource { get; set; }
}

internal sealed record ScenarioRule(Guid Id, Guid ScenarioId, string Event, string Trigger, bool Enabled = true);
internal sealed record OverlayPlacement(OverlayWidget Widget, string Display, double X, double Y);
internal sealed record ClipShelf(Guid Id, string Name, Guid[] Entries);

internal sealed record RecordingOptions(int Fps = 30, int Height = 0, int Crf = 24, string Speed = "ultrafast",
    bool Cursor = true, int ReplaySeconds = 30)
{
    internal RecordingOptions Normalize() => new(Math.Clamp(Fps, 15, 60), Height is 720 or 1080 or 1440 or 2160 ? Height : 0,
        Math.Clamp(Crf, 16, 34), Speed is "ultrafast" or "veryfast" or "fast" ? Speed : "ultrafast", Cursor,
        Math.Clamp(ReplaySeconds, 10, 120));
}

internal sealed record DeskScenario(Guid Id, string Name, DisplayRotation.ScreenLayout[]? Layout, AudioScene? Audio,
    string? SnapMode, bool UseAudioInputs, string? Microphone, string? SystemAudio, bool? ClipboardHotkey = null);

internal sealed record AudioScene(string Name, int Percent, bool Muted)
{
    public string Label => $"{Name} · {Percent}%{(Muted ? " · " + UiLanguage.T("MutedBadge") : "")}";
}

internal sealed class WorkspaceProfile
{
    public string Name { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string DeviceLabel { get; set; } = "";
    public int Orientation { get; set; }
    public uint Width { get; set; }
    public uint Height { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public uint Frequency { get; set; }
    public DateTime SavedAt { get; set; }
    public string Description => $"{Orientation * 90}°  ·  {Width} × {Height}  ·  {X}, {Y}";
}

internal sealed record DisplayItem(string DeviceName, string Label, int Width, int Height);
internal sealed record HotkeyOption(uint VirtualKey, string Label);
internal sealed record ArrangementProfile(string Name, DisplayRotation.ScreenLayout[] Screens)
{
    public string Label => Name;
}
