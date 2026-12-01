using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace EnigmaControl;

internal readonly record struct DisplayModeSnapshot(int Orientation, uint Width, uint Height, int X, int Y, uint Frequency);

internal static class DisplayRotation
{
    private const int CurrentSettings = -1, DispChangeSuccessful = 0, DispChangeBadMode = -2;
    private const uint DmPosition = 0x20, DmDisplayOrientation = 0x80, DmPelsWidth = 0x80000, DmPelsHeight = 0x100000, DmDisplayFrequency = 0x00400000;
    private const uint CdsTest = 0x02, CdsUpdateRegistry = 0x01;
    private const uint CdsNoReset = 0x10000000, CdsSetPrimary = 0x10;

    internal sealed record ScreenLayout(string Device, bool Primary, DisplayModeSnapshot Mode)
    {
        public System.Drawing.Rectangle Bounds => new(Mode.X, Mode.Y, (int)Mode.Width, (int)Mode.Height);
    }

    internal static ScreenLayout[] ReadLayout() => System.Windows.Forms.Screen.AllScreens
        .Select(screen => (Screen: screen, Mode: GetCurrent(screen.DeviceName)))
        .Where(entry => entry.Mode.HasValue)
        .Select(entry => new ScreenLayout(entry.Screen.DeviceName, entry.Screen.Primary, entry.Mode!.Value))
        .OrderBy(entry => entry.Device, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    internal static DisplayModeSnapshot[] AvailableModes(string device, int orientation)
    {
        var current = NewMode();
        if (!EnumDisplaySettings(device, CurrentSettings, ref current)) return [];
        var result = new HashSet<DisplayModeSnapshot>();
        for (var index = 0; ; index++)
        {
            var mode = NewMode();
            if (!EnumDisplaySettings(device, index, ref mode)) break;
            if (mode.dmDisplayOrientation != current.dmDisplayOrientation || mode.dmBitsPerPel != current.dmBitsPerPel ||
                mode.dmPelsWidth == 0 || mode.dmPelsHeight == 0 || mode.dmDisplayFrequency <= 1) continue;
            result.Add(WithOrientation(ToSnapshot(mode), orientation) with { X = 0, Y = 0 });
        }
        result.Add(WithOrientation(ToSnapshot(current), orientation) with { X = 0, Y = 0 });
        return result.OrderByDescending(mode => (long)mode.Width * mode.Height).ThenByDescending(mode => mode.Frequency).ToArray();
    }

    internal static DisplayModeSnapshot WithOrientation(DisplayModeSnapshot mode, int orientation) =>
        (mode.Orientation % 2 == orientation % 2)
            ? mode with { Orientation = orientation }
            : mode with { Orientation = orientation, Width = mode.Height, Height = mode.Width };

    internal static DisplayModeSnapshot? WithRememberedPosition(string device, DisplayModeSnapshot mode)
    {
        if (!PositionStore.Load().TryGetValue(device, out var positions)) return null;
        if (!positions.TryGetValue(OrientationKey(mode.Orientation), out var saved) &&
            !positions.TryGetValue(mode.Orientation % 2 == 0 ? "landscape" : "portrait", out saved))
            return null;
        return mode with { X = saved.X, Y = saved.Y };
    }

    internal static ScreenLayout[] Normalize(IReadOnlyList<ScreenLayout> layout)
    {
        var origin = layout.FirstOrDefault(screen => screen.Primary);
        if (origin is null) return layout.ToArray();
        return layout.Select(screen => screen with
        {
            Mode = screen.Mode with { X = screen.Mode.X - origin.Mode.X, Y = screen.Mode.Y - origin.Mode.Y }
        }).ToArray();
    }

    // Stage positions together so Windows never has to apply an intermediate layout.
    internal static int ApplyLayoutModes(IReadOnlyList<ScreenLayout> requested)
    {
        var current = ReadLayout();
        if (requested.Count != current.Length || current.Count(screen => screen.Primary) != 1 ||
            requested.Count(screen => screen.Primary) != 1 ||
            requested.Select(screen => screen.Device).Distinct().Count() != current.Length ||
            requested.Any(target => !current.Any(screen => screen.Device == target.Device) ||
                target.Mode.Orientation is < 0 or > 3 || target.Mode.Width == 0 || target.Mode.Height == 0))
            return -5;

        var changes = new List<(string Device, DevMode Before, DevMode After, bool WasPrimary, bool IsPrimary)>();
        var primaryChanged = current.Single(screen => screen.Primary).Device != requested.Single(screen => screen.Primary).Device;
        foreach (var target in Normalize(requested).OrderByDescending(screen => screen.Primary))
        {
            var mode = NewMode();
            if (!EnumDisplaySettings(target.Device, CurrentSettings, ref mode)) return -1;
            var wasPrimary = current.Any(screen => screen.Device == target.Device && screen.Primary);
            if (!primaryChanged && ToSnapshot(mode) == target.Mode) continue;
            const uint modeFields = DmPosition | DmDisplayOrientation | DmPelsWidth | DmPelsHeight;
            mode.dmFields = modeFields | (mode.dmDisplayFrequency > 1 ? DmDisplayFrequency : 0);
            var after = mode;
            after.dmPositionX = target.Mode.X;
            after.dmPositionY = target.Mode.Y;
            after.dmPelsWidth = target.Mode.Width;
            after.dmPelsHeight = target.Mode.Height;
            after.dmDisplayFrequency = target.Mode.Frequency;
            after.dmDisplayOrientation = (uint)target.Mode.Orientation;
            after.dmFields = modeFields | (target.Mode.Frequency > 1 ? DmDisplayFrequency : 0);
            var testMode = after;
            testMode.dmFields &= ~DmPosition;
            var check = ChangeDisplaySettingsEx(target.Device, ref testMode, IntPtr.Zero, CdsTest, IntPtr.Zero);
            if (check != 0) return check;
            changes.Add((target.Device, mode, after, wasPrimary, target.Primary));
        }
        if (changes.Count == 0) return 0;

        int result = 0;
        var staged = 0;
        foreach (var change in changes)
        {
            var mode = change.After;
            var flags = CdsUpdateRegistry | CdsNoReset | (primaryChanged && change.IsPrimary ? CdsSetPrimary : 0);
            result = ChangeDisplaySettingsEx(change.Device, ref mode, IntPtr.Zero, flags, IntPtr.Zero);
            if (result != 0) break;
            staged++;
        }
        if (result == 0) result = CommitDisplaySettings(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        if (result == 0) return 0;

        foreach (var change in (primaryChanged ? changes : changes.Take(staged)).OrderByDescending(change => change.WasPrimary))
        {
            var before = change.Before;
            var flags = CdsUpdateRegistry | CdsNoReset | (primaryChanged && change.WasPrimary ? CdsSetPrimary : 0);
            ChangeDisplaySettingsEx(change.Device, ref before, IntPtr.Zero, flags, IntPtr.Zero);
        }
        if (staged > 0 || primaryChanged) CommitDisplaySettings(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
        return result;
    }

    internal static void RememberLayout(IEnumerable<ScreenLayout> layout)
    {
        var positions = PositionStore.Load();
        foreach (var screen in layout)
        {
            if (!positions.TryGetValue(screen.Device, out var modes))
                positions[screen.Device] = modes = new();
            modes[OrientationKey(screen.Mode.Orientation)] = new SavedPosition(screen.Mode.X, screen.Mode.Y);
        }
        PositionStore.Save(positions);
    }

    public static DisplayModeSnapshot? GetCurrent(string deviceName)
    {
        var mode = NewMode();
        if (!EnumDisplaySettings(deviceName, CurrentSettings, ref mode)) return null;
        return ToSnapshot(mode);
    }

    public static string? Toggle(string deviceName)
    {
        var snapshot = GetCurrent(deviceName);
        if (snapshot is null) return "Не удалось прочитать режим дисплея.";
        var orientation = snapshot.Value.Orientation is 1 or 3 ? 0 : 1;
        return SetOrientation(deviceName, orientation);
    }

    public static string? SetOrientation(string deviceName, int targetOrientation)
    {
        if (targetOrientation is < 0 or > 3) return "Неизвестная ориентация дисплея.";
        var mode = NewMode();
        if (!EnumDisplaySettings(deviceName, CurrentSettings, ref mode)) return "Не удалось прочитать настройки дисплея.";

        var oldOrientation = mode.dmDisplayOrientation;
        var positions = PositionStore.Load();
        var devicePositions = positions.GetValueOrDefault(deviceName) ?? new Dictionary<string, SavedPosition>();
        devicePositions[OrientationKey((int)oldOrientation)] = new SavedPosition(mode.dmPositionX, mode.dmPositionY);
        positions[deviceName] = devicePositions;

        var orientationKey = OrientationKey(targetOrientation);
        if (devicePositions.TryGetValue(orientationKey, out var saved))
        {
            mode.dmPositionX = saved.X;
            mode.dmPositionY = saved.Y;
        }
        else if (devicePositions.TryGetValue(targetOrientation % 2 == 0 ? "landscape" : "portrait", out var legacySaved))
        {
            mode.dmPositionX = legacySaved.X;
            mode.dmPositionY = legacySaved.Y;
        }
        if (System.Windows.Forms.Screen.AllScreens.Any(screen => screen.DeviceName == deviceName && screen.Primary))
            mode.dmPositionX = mode.dmPositionY = 0;

        mode.dmDisplayOrientation = (uint)targetOrientation;
        if ((oldOrientation & 1) != (targetOrientation & 1)) (mode.dmPelsWidth, mode.dmPelsHeight) = (mode.dmPelsHeight, mode.dmPelsWidth);
        mode.dmFields = DmPosition | DmDisplayOrientation | DmPelsWidth | DmPelsHeight;
        var error = ApplyMode(deviceName, ref mode);
        if (error is null) PositionStore.Save(positions);
        return error;
    }

    public static string? ApplyWorkspace(string deviceName, DisplayModeSnapshot snapshot)
    {
        var mode = NewMode();
        if (!EnumDisplaySettings(deviceName, CurrentSettings, ref mode)) return "Не удалось получить текущий режим дисплея.";
        var positions = PositionStore.Load();
        var devicePositions = positions.GetValueOrDefault(deviceName) ?? new Dictionary<string, SavedPosition>();
        devicePositions[OrientationKey((int)mode.dmDisplayOrientation)] = new SavedPosition(mode.dmPositionX, mode.dmPositionY);
        devicePositions[OrientationKey(snapshot.Orientation)] = new SavedPosition(snapshot.X, snapshot.Y);
        positions[deviceName] = devicePositions;

        mode.dmDisplayOrientation = (uint)snapshot.Orientation;
        mode.dmPelsWidth = snapshot.Width;
        mode.dmPelsHeight = snapshot.Height;
        var primary = System.Windows.Forms.Screen.AllScreens.Any(screen => screen.DeviceName == deviceName && screen.Primary);
        mode.dmPositionX = primary ? 0 : snapshot.X;
        mode.dmPositionY = primary ? 0 : snapshot.Y;
        if (snapshot.Frequency > 0) mode.dmDisplayFrequency = snapshot.Frequency;
        mode.dmFields = DmPosition | DmDisplayOrientation | DmPelsWidth | DmPelsHeight | (snapshot.Frequency > 0 ? DmDisplayFrequency : 0);
        var error = ApplyMode(deviceName, ref mode);
        if (error is null) PositionStore.Save(positions);
        return error;
    }

    private static string? ApplyMode(string deviceName, ref DevMode mode)
    {
        var test = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsTest, IntPtr.Zero);
        if (test != DispChangeSuccessful)
            return test == DispChangeBadMode ? "Дисплей не поддерживает выбранное сочетание разрешения и ориентации." : $"Проверка режима завершилась с кодом {test}.";
        var applied = ChangeDisplaySettingsEx(deviceName, ref mode, IntPtr.Zero, CdsUpdateRegistry, IntPtr.Zero);
        return applied == DispChangeSuccessful ? null : $"Windows не смогла применить режим (код {applied}).";
    }

    private static DevMode NewMode() => new() { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
    private static DisplayModeSnapshot ToSnapshot(DevMode mode) => new((int)mode.dmDisplayOrientation, mode.dmPelsWidth, mode.dmPelsHeight, mode.dmPositionX, mode.dmPositionY, mode.dmDisplayFrequency);
    private static string OrientationKey(int orientation) => $"rotation_{orientation * 90}";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DevMode devMode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string deviceName, ref DevMode devMode, IntPtr hwnd, uint flags, IntPtr lParam);
    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)]
    private static extern int CommitDisplaySettings(string? deviceName, IntPtr mode, IntPtr hwnd, uint flags, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    private sealed record SavedPosition(int X, int Y);
    private static class PositionStore
    {
        private static readonly string CurrentPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EnigmaControl", "positions.json");
        private static readonly string[] LegacyPaths =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EnigmaPivot", "positions.json"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MonitorFlip", "positions.json")
        ];
        public static Dictionary<string, Dictionary<string, SavedPosition>> Load()
        {
            try
            {
                var path = File.Exists(CurrentPath) ? CurrentPath : LegacyPaths.FirstOrDefault(File.Exists);
                if (path is not null) return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, SavedPosition>>>(File.ReadAllText(path)) ?? new();
            }
            catch { }
            return new();
        }
        public static void Save(Dictionary<string, Dictionary<string, SavedPosition>> profiles)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(CurrentPath)!); File.WriteAllText(CurrentPath, JsonSerializer.Serialize(profiles, new JsonSerializerOptions { WriteIndented = true })); }
            catch { }
        }
    }
}
