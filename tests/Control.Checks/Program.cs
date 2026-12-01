using System.IO;
using EnigmaControl;

if (args.Contains("--claim"))
{
    bool claimed = HubLink.ClaimLaunch();
    if (Environment.GetEnvironmentVariable("ENIGMA_HUB_TICKET") != null || Environment.GetEnvironmentVariable("ENIGMA_HUB_ENDPOINT") != null) return 2;
    Console.WriteLine(claimed ? "accepted" : "rejected");
    return 0;
}

var root = Path.Combine(Path.GetTempPath(), "EnigmaControl-checks-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int checks = 0;
void Check(bool value, string label) { if (!value) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
try
{
    var file = Path.Combine(root, "settings.json");
    var legacy = Path.Combine(root, "legacy.json");
    var store = new PreferencesStore(file, legacy);
    var fresh = store.Load();
    Check(fresh.Status == PreferencesStore.LoadStatus.Normal, "fresh settings");
    fresh.Preferences.Language = "en";
    Check(store.TrySave(fresh.Preferences), "first atomic save");
    fresh.Preferences.Language = "ru";
    Check(store.TrySave(fresh.Preferences), "save previous valid backup");
    File.WriteAllText(file, "{broken");
    store = new PreferencesStore(file, legacy);
    var recovery = store.Load();
    Check(recovery.Status == PreferencesStore.LoadStatus.Recovered && recovery.Preferences.Language == "en", "recover backup");
    Check(store.TrySave(recovery.Preferences) && Directory.GetFiles(root, "*.damaged-*").Any(p => File.ReadAllText(p) == "{broken"), "preserve corrupt original");
    var invalid = Path.Combine(root, "invalid.json");
    File.WriteAllText(invalid, "{\"Scenarios\":[{\"Id\":\"48a26181-1140-4a7e-9c90-a59572533233\",\"Name\":null}]}");
    Check(new PreferencesStore(invalid, legacy).Load().Status == PreferencesStore.LoadStatus.Damaged, "reject null scenario name before import");
    var unreadable = Path.Combine(root, "locked.json");
    File.WriteAllText(unreadable, "{}");
    using (var locked = new FileStream(unreadable, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var lockedStore = new PreferencesStore(unreadable, legacy);
        Check(lockedStore.Load().Status == PreferencesStore.LoadStatus.Unreadable && !lockedStore.TrySave(new()), "locked settings remain unchanged");
    }
    Check(new RecordingOptions(999, -1, 99, "invalid", true, 999).Normalize() == new RecordingOptions(60, 0, 34, "ultrafast", true, 120), "normalize recorder options");
    foreach (var endpoint in new[] { "https://example.com/claim", "http://127.0.0.1/claim?x=1", "http://user@127.0.0.1/claim" })
    {
        Environment.SetEnvironmentVariable("ENIGMA_HUB_ENDPOINT", endpoint);
        Environment.SetEnvironmentVariable("ENIGMA_HUB_TICKET", "forged");
        Check(!HubLink.ClaimLaunch(), "reject unsafe endpoint " + endpoint);
    }
    Console.WriteLine($"All {checks} Control checks passed");
    return 0;
}
finally
{
    foreach (var path in Directory.GetFiles(root)) File.Delete(path);
    Directory.Delete(root);
}
