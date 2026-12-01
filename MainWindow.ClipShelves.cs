using System.Windows;
using System.Windows.Controls;

namespace EnigmaControl;

public partial class MainWindow
{
    private sealed record ShelfChoice(string Label, ClipShelf? Shelf);
    private bool _updatingShelves;
    private ClipShelf? SelectedShelf => (ClipShelfPicker.SelectedItem as ShelfChoice)?.Shelf;
    private ClipShelf? TargetShelf => ClipShelfTarget.SelectedItem as ClipShelf;

    private void RefreshShelves(Guid? prefer = null)
    {
        var id = prefer ?? SelectedShelf?.Id;
        var target = prefer ?? TargetShelf?.Id;
        _updatingShelves = true;
        try
        {
            var items = new[] { new ShelfChoice(T("ClipAllItems"), null) }
                .Concat(_preferences.ClipShelves.Select(shelf => new ShelfChoice($"{shelf.Name} · {shelf.Entries.Length}", shelf))).ToArray();
            ClipShelfPicker.ItemsSource = items;
            ClipShelfPicker.SelectedItem = items.FirstOrDefault(item => item.Shelf?.Id == id) ?? items[0];
            ClipShelfTarget.ItemsSource = _preferences.ClipShelves.ToArray();
            ClipShelfTarget.SelectedItem = _preferences.ClipShelves.FirstOrDefault(shelf => shelf.Id == target) ?? _preferences.ClipShelves.FirstOrDefault();
        }
        finally { _updatingShelves = false; }
        UpdateShelfActions();
    }

    private void ClipShelfTarget_Changed(object sender, SelectionChangedEventArgs e)
    { if (!_updatingShelves && _clipReady) UpdateShelfActions(); }

    private void ClipShelf_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingShelves || !_clipReady) return;
        RefreshClips();
        UpdateShelfActions();
    }

    private void UpdateShelfActions()
    {
        if (ClipShelfAdd is null || ClipShelfRemove is null) return;
        var shelf = SelectedShelf;
        var selected = ClipList.SelectedItem as ClipEntry;
        ClipShelfAdd.IsEnabled = TargetShelf is { } target && selected is not null && !target.Entries.Contains(selected.Id);
        ClipShelfRemove.IsEnabled = shelf is not null && selected is not null && shelf.Entries.Contains(selected.Id);
        ClipShelfQueue.IsEnabled = shelf is { Entries.Length: > 0 };
        ClipShelfDelete.IsEnabled = shelf is not null;
    }

    private bool CommitShelves(List<ClipShelf> shelves, Guid? id)
    {
        var previous = _preferences.ClipShelves;
        _preferences.ClipShelves = shelves;
        if (!TrySavePreferences())
        {
            _preferences.ClipShelves = previous;
            ClipMessage.Text = T("LocalSaveError");
            return false;
        }
        RefreshShelves(id);
        RefreshClips();
        return true;
    }

    private void CreateShelf_Click(object sender, RoutedEventArgs e)
    {
        var name = ClipShelfName.Text.Trim();
        if (name.Length == 0) { ClipMessage.Text = T("EnterName"); ClipShelfName.Focus(); return; }
        if (_preferences.ClipShelves.FirstOrDefault(shelf => shelf.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } existing)
        { RefreshShelves(existing.Id); RefreshClips(); return; }
        var shelf = new ClipShelf(Guid.NewGuid(), name, []);
        if (CommitShelves(_preferences.ClipShelves.Append(shelf).ToList(), shelf.Id))
        {
            ClipShelfPicker.SelectedIndex = 0;
            ClipShelfName.Clear();
            JumpToSection(ClipHistoryHeading);
        }
    }

    private void AddToShelf_Click(object sender, RoutedEventArgs e)
    {
        if (TargetShelf is not { } shelf || ClipList.SelectedItem is not ClipEntry entry || shelf.Entries.Contains(entry.Id)) return;
        if (!entry.Pinned && _clips.Where(item => item.Pinned).Sum(Estimate) + Estimate(entry) > 28_000_000)
        { ClipMessage.Text = T("ClipLimit"); return; }
        var updated = shelf with { Entries = [.. shelf.Entries, entry.Id] };
        if (CommitShelves(_preferences.ClipShelves.Select(item => item.Id == shelf.Id ? updated : item).ToList(), SelectedShelf?.Id))
        { entry.Pinned = true; UpdateClipStore(); }
    }

    private void RemoveFromShelf_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShelf is not { } shelf || ClipList.SelectedItem is not ClipEntry entry) return;
        var updated = shelf with { Entries = shelf.Entries.Where(id => id != entry.Id).ToArray() };
        CommitShelves(_preferences.ClipShelves.Select(item => item.Id == shelf.Id ? updated : item).ToList(), shelf.Id);
    }

    private void DeleteShelf_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShelf is { } shelf) CommitShelves(_preferences.ClipShelves.Where(item => item.Id != shelf.Id).ToList(), null);
    }

    private void QueueShelf_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedShelf is not { } shelf) return;
        var existing = _clips.Select(item => item.Id).ToHashSet();
        foreach (var id in shelf.Entries.Where(existing.Contains).Take(Math.Max(0, 50 - _pasteQueue.Count))) _pasteQueue.Enqueue(id);
        RefreshClips();
    }

    private void PruneShelfEntries()
    {
        if (_preferences.ClipShelves.Count == 0) return;
        var existing = _clips.Select(item => item.Id).ToHashSet();
        if (!_preferences.ClipShelves.Any(shelf => shelf.Entries.Any(id => !existing.Contains(id)))) return;
        _preferences.ClipShelves = _preferences.ClipShelves.Select(shelf => shelf with { Entries = shelf.Entries.Where(existing.Contains).ToArray() }).ToList();
        TrySavePreferences();
        if (ClipPage.IsVisible) RefreshShelves();
    }
}
