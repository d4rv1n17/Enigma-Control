using System.IO;
using System.Text.Json;

namespace EnigmaControl;

internal sealed class PreferencesStore(string path, string legacyPath)
{
    internal enum LoadStatus { Normal, Recovered, Damaged, Unreadable }
    private enum FileStatus { Missing, Valid, Invalid, Unreadable }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IgnoreReadOnlyProperties = true };
    private readonly string _backup = path + ".bak";
    private bool _writesBlocked;

    internal (ControlPreferences Preferences, LoadStatus Status) Load()
    {
        var primary = Read(path);
        if (primary.Preferences is { } current) return (current, LoadStatus.Normal);

        var backup = Read(_backup);
        _writesBlocked = primary.Status == FileStatus.Unreadable || backup.Status == FileStatus.Unreadable;
        if (backup.Preferences is { } recovered) return (recovered, LoadStatus.Recovered);
        if (_writesBlocked) return (new(), LoadStatus.Unreadable);
        if (primary.Status == FileStatus.Invalid || backup.Status == FileStatus.Invalid)
            return (new(), LoadStatus.Damaged);

        var legacy = Read(legacyPath);
        _writesBlocked = legacy.Status == FileStatus.Unreadable;
        return (legacy.Preferences ?? new(), legacy.Status switch
        {
            FileStatus.Invalid => LoadStatus.Damaged,
            FileStatus.Unreadable => LoadStatus.Unreadable,
            _ => LoadStatus.Normal
        });
    }

    internal bool TrySave(ControlPreferences preferences)
    {
        if (_writesBlocked) return false;
        var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var primary = Read(path);
            if (primary.Status == FileStatus.Unreadable) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, preferences, Json);
                stream.Flush(flushToDisk: true);
            }

            if (primary.Status == FileStatus.Missing)
                File.Move(pending, path);
            else if (primary.Status == FileStatus.Invalid)
                File.Replace(pending, path, DamagedName(path));
            else
            {
                var backup = Read(_backup);
                if (backup.Status == FileStatus.Unreadable) return false;
                if (backup.Status == FileStatus.Invalid) File.Move(_backup, DamagedName(_backup));
                File.Replace(pending, path, _backup);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(pending); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string DamagedName(string file) => $"{file}.damaged-{Guid.NewGuid():N}";

    private static (FileStatus Status, ControlPreferences? Preferences) Read(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var preferences = JsonSerializer.Deserialize<ControlPreferences>(stream, Json);
            if (preferences is null) return (FileStatus.Invalid, null);
            preferences.Workspaces ??= [];
            preferences.Arrangements ??= [];
            preferences.AudioScenes ??= [];
            preferences.Scenarios ??= [];
            preferences.Recording = (preferences.Recording ?? new RecordingOptions()).Normalize();
            preferences.OverlayPlacements ??= [];
            preferences.ScenarioRules ??= [];
            preferences.ClipShelves ??= [];
            preferences.ToolkitKeys ??= [];
            preferences.ClipExcludedApps ??= "";
            if (preferences.Workspaces.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name)) ||
                preferences.Arrangements.Any(item => item?.Screens is null || item.Screens.Any(screen => screen is null)) ||
                preferences.AudioScenes.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name)) ||
                preferences.Scenarios.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name) || item.Layout?.Any(screen => screen is null) == true) ||
                preferences.OverlayPlacements.Any(item => item is null) ||
                preferences.ScenarioRules.Any(item => item is null || string.IsNullOrWhiteSpace(item.Trigger)) ||
                preferences.ClipShelves.Any(item => item?.Entries is null || string.IsNullOrWhiteSpace(item.Name)))
                return (FileStatus.Invalid, null);
            return (FileStatus.Valid, preferences);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return (FileStatus.Missing, null);
        }
        catch (JsonException) { return (FileStatus.Invalid, null); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return (FileStatus.Unreadable, null);
        }
    }
}
