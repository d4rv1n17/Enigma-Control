using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clipboard = System.Windows.Clipboard;
using DataObject = System.Windows.DataObject;
using DataFormats = System.Windows.DataFormats;

namespace EnigmaControl;

public partial class MainWindow
{
    private const int ClipboardUpdate = 0x031D;
    private const int ClipPickerHotkey = 41, ClipQueueHotkey = 42;
    private const string PrivateClipMarker = "ExcludeClipboardContentFromMonitorProcessing";
    private readonly DispatcherTimer _clipSave = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly Queue<Guid> _pasteQueue = new();
    private List<ClipEntry> _clips = [];
    private bool _clipListener, _clipReady;
    private bool _queuePasting;
    private Window? _quickClip;
    private ClipEntry? _clipPreviewEntry;
    private bool _refreshingClips;

    private void InitializeClip()
    {
        _clips = ClipboardVault.Load();
        _clipSave.Tick += (_, _) =>
        {
            if (_introRun is not null) return;
            _clipSave.Stop();
            SaveClips();
        };
        ClipRecording.IsChecked = _preferences.ClipEnabled;
        ClipExcluded.Text = _preferences.ClipExcludedApps;
        ClipRetention.ItemsSource = new[] { 1, 7, 14, 30, 90 };
        ClipRetention.SelectedItem = Math.Clamp(_preferences.ClipRetentionDays, 1, 90);
        _clipReady = true;
        if (_preferencesLoadStatus == PreferencesStore.LoadStatus.Normal) PruneClips();
        RefreshShelves();
        RefreshClips();
    }

    private void EnableClipListener(IntPtr hwnd)
    {
        _clipListener = AddClipboardFormatListener(hwnd);
    }

    private void CloseClip(IntPtr hwnd)
    {
        if (_clipListener) RemoveClipboardFormatListener(hwnd);
        UnregisterHotKey(hwnd, ClipPickerHotkey);
        UnregisterHotKey(hwnd, ClipQueueHotkey);
        if (_clipSave.IsEnabled) { _clipSave.Stop(); SaveClips(); }
        _quickClip?.Close();
    }

    private async void ReadClipboardChange()
    {
        if (!_clipReady || !_preferences.ClipEnabled) return;
        var sequence = GetClipboardSequenceNumber();
        var owner = DesktopCapture.ProcessName(DesktopCapture.GetClipboardOwner());
        var origin = DesktopCapture.ProcessName(DesktopCapture.GetForegroundWindow());
        if (IsClipExcluded(owner) || IsClipExcluded(origin)) return;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (!_preferences.ClipEnabled || sequence != GetClipboardSequenceNumber()) return;
            try
            {
                var data = Clipboard.GetDataObject();
                if (data is null || data.GetDataPresent(PrivateClipMarker, false) ||
                    IsHistoryDenied(data)) return;

                ClipEntry? entry = null;
                if (data.GetDataPresent(DataFormats.UnicodeText, true) &&
                    data.GetData(DataFormats.UnicodeText, true) is string text &&
                    text.Length is > 0 and <= 128_000 && !string.IsNullOrWhiteSpace(text))
                {
                    var rtf = data.GetDataPresent(DataFormats.Rtf, false) ? data.GetData(DataFormats.Rtf, false) as string : null;
                    entry = new ClipEntry
                    {
                        Text = text, Rtf = rtf?.Length <= 256_000 ? rtf : null,
                        Kind = Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? "Link" : "Text",
                        Fingerprint = Hash(Encoding.UTF8.GetBytes(text))
                    };
                }
                else if (Clipboard.ContainsImage() && Clipboard.GetImage() is { } image &&
                         (long)image.PixelWidth * image.PixelHeight <= 12_000_000)
                {
                    var png = LocalWorkspace.Png(image);
                    if (png.Length <= 4_000_000) entry = new ClipEntry { Kind = "Image", Png = png, Fingerprint = Hash(png) };
                }
                if (entry is not null)
                {
                    entry.Source = string.IsNullOrEmpty(owner) ? origin : owner;
                    AddClip(entry);
                }
                return;
            }
            catch (ExternalException) { await Task.Delay(35); }
            catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { return; }
        }
    }

    private static bool IsHistoryDenied(System.Windows.IDataObject data)
    {
        if (!data.GetDataPresent("CanIncludeInClipboardHistory", false)) return false;
        var value = data.GetData("CanIncludeInClipboardHistory", false);
        return value switch
        {
            int number => number == 0,
            byte[] bytes => bytes.Length >= 4 && BitConverter.ToInt32(bytes) == 0,
            MemoryStream stream => stream.Length >= 4 && BitConverter.ToInt32(stream.ToArray()) == 0,
            _ => true
        };
    }

    private bool IsClipExcluded(string name) => _preferences.ClipExcludedApps.Split([';', ',', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Any(item => Path.GetFileNameWithoutExtension(item).Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private void AddClip(ClipEntry entry)
    {
        var duplicate = _clips.FirstOrDefault(item => item.Fingerprint == entry.Fingerprint);
        if (duplicate is not null)
        {
            duplicate.Copied = DateTimeOffset.Now;
            duplicate.Source = entry.Source;
            duplicate.Rtf = entry.Rtf ?? duplicate.Rtf;
            duplicate.CaptureFile = entry.CaptureFile ?? duplicate.CaptureFile;
        }
        else _clips.Insert(0, entry);
        UpdateClipStore();
    }

    private void PruneClips()
    {
        var oldest = DateTimeOffset.Now.AddDays(-Math.Clamp(_preferences.ClipRetentionDays, 1, 90));
        _clips.RemoveAll(entry => !entry.Pinned && entry.Copied < oldest);
        var byteSize = _clips.Where(entry => entry.Pinned).Sum(entry => Estimate(entry));
        var count = 0;
        foreach (var entry in _clips.Where(entry => !entry.Pinned).OrderByDescending(entry => entry.Copied).ToArray())
        {
            var size = Estimate(entry);
            if (++count > 250 || byteSize + size > 28_000_000) _clips.Remove(entry);
            else byteSize += size;
        }
    }

    private static long Estimate(ClipEntry entry) =>
        (entry.Png?.Length ?? 0) + 2L * (entry.Text.Length + (entry.Rtf?.Length ?? 0)) + 512;

    private void UpdateClipStore()
    {
        PruneClips();
        PruneShelfEntries();
        RemoveMissingQueueEntries();
        RefreshClips();
        _clipSave.Stop();
        _clipSave.Start();
    }

    private void SaveClips()
    {
        try { ClipboardVault.Save(_clips); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { ClipMessage.Text = T("LocalSaveError"); }
    }

    private IEnumerable<ClipEntry> SearchClips(string query, bool pinnedOnly = false)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return _clips.Where(entry => (!pinnedOnly || entry.Pinned) &&
            words.All(word => $"{entry.Title} {entry.Text} {entry.Source} {entry.Summary}".Contains(word, StringComparison.CurrentCultureIgnoreCase)))
            .OrderByDescending(entry => entry.Pinned).ThenByDescending(entry => entry.Copied);
    }

    private void RefreshClips()
    {
        if (!_clipReady || !ClipPage.IsVisible) return;
        var id = (ClipList.SelectedItem as ClipEntry)?.Id;
        var shelfIds = SelectedShelf?.Entries.ToHashSet();
        var matches = SearchClips(ClipSearch.Text, ClipOnlyPinned.IsChecked == true)
            .Where(entry => shelfIds is null || shelfIds.Contains(entry.Id)).ToArray();
        _refreshingClips = true;
        try
        {
            ClipList.ItemsSource = matches;
            ClipList.SelectedItem = matches.FirstOrDefault(entry => entry.Id == id) ?? matches.FirstOrDefault();
        }
        finally { _refreshingClips = false; }
        ClipHistoryEmpty.Text = T(string.IsNullOrWhiteSpace(ClipSearch.Text) && ClipOnlyPinned.IsChecked != true ? "ClipEmptyHistory" : "EmptySearch");
        ClipHistoryEmpty.Visibility = ClipList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateClipPreview();
        UpdateShelfActions();
        ClipQueueCount.Text = $"{T("ClipQueue")} · {_pasteQueue.Count}";
        ClipQueueList.ItemsSource = _pasteQueue.Select(item => _clips.FirstOrDefault(clip => clip.Id == item)?.Caption ?? "").ToArray();
    }

    private void ClipSearch_Changed(object sender, RoutedEventArgs e) => RefreshClips();

    private void ClipSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingClips) { UpdateClipPreview(); if (_clipReady) UpdateShelfActions(); }
    }

    private void UpdateClipPreview()
    {
        if (!_clipReady || !ClipPage.IsVisible) return;
        var entry = ClipList.SelectedItem as ClipEntry;
        var showPreview = entry is not null && ClipEntryActions.Visibility != Visibility.Visible;
        ClipPreviewEmpty.Visibility = entry is null ? Visibility.Visible : Visibility.Collapsed;
        ClipEntryActions.Visibility = entry is null ? Visibility.Collapsed : Visibility.Visible;
        ClipPreviewText.Text = entry?.Text ?? "";
        if (!ReferenceEquals(entry, _clipPreviewEntry))
        {
            _clipPreviewEntry = entry;
            ClipPreviewImage.Source = null;
            try
            {
                if (entry?.Png is { } png) ClipPreviewImage.Source = LocalWorkspace.Image(png);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or FormatException or ArgumentException)
            { ClipMessage.Text = T("SnapFailed"); }
            ClipPreviewImage.Visibility = ClipPreviewImage.Source is null ? Visibility.Collapsed : Visibility.Visible;
            ClipTitle.Text = entry?.Title ?? "";
            ClipTemplate.IsChecked = entry?.Template == true;
        }
        ClipEntryActions.IsEnabled = entry is not null;
        ClipOcr.IsEnabled = ClipPreviewImage.Source is not null;
        ClipOpenCapture.IsEnabled = entry?.CaptureFile is not null;
        ClipOpenLink.IsEnabled = entry?.Kind == "Link";
        ClipPin.Content = T(entry?.Pinned == true ? "ClipUnpin" : "ClipPin");
        if (showPreview && ClipPage.IsVisible) AnimatePage(ClipEntryActions);
    }

    private void ClipOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (!_clipReady) return;
        var before = (_preferences.ClipEnabled, _preferences.ClipExcludedApps, _preferences.ClipRetentionDays);
        _preferences.ClipEnabled = ClipRecording.IsChecked == true;
        _preferences.ClipExcludedApps = ClipExcluded.Text;
        if (ClipRetention.SelectedItem is int days) _preferences.ClipRetentionDays = days;
        if (!TrySavePreferences())
        {
            (_preferences.ClipEnabled, _preferences.ClipExcludedApps, _preferences.ClipRetentionDays) = before;
            _clipReady = false;
            ClipRecording.IsChecked = before.ClipEnabled;
            _clipReady = true;
            ClipMessage.Text = T("LocalSaveError");
            return;
        }
        UpdateClipStore();
        RebuildTrayMenu();
    }

    private void ToggleClipRecording() => ClipRecording.IsChecked = ClipRecording.IsChecked != true;

    private void PinClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipEntry entry) return;
        if (!entry.Pinned && _clips.Where(item => item.Pinned).Sum(Estimate) + Estimate(entry) > 28_000_000)
        {
            ClipMessage.Text = T("ClipLimit");
            return;
        }
        entry.Pinned = !entry.Pinned;
        UpdateClipStore();
        ClipPin.Content = T(entry.Pinned ? "ClipUnpin" : "ClipPin");
    }

    private void RenameClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipEntry entry) return;
        var template = entry.Kind != "Image" && ClipTemplate.IsChecked == true;
        if (template && !entry.Pinned && _clips.Where(item => item.Pinned).Sum(Estimate) + Estimate(entry) > 28_000_000)
        {
            ClipMessage.Text = T("ClipLimit");
            return;
        }
        entry.Title = ClipTitle.Text.Trim();
        entry.Template = template;
        if (entry.Template) entry.Pinned = true;
        UpdateClipStore();
    }

    private void RemoveClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipEntry entry) return;
        _clips.Remove(entry);
        RemoveMissingQueueEntries();
        UpdateClipStore();
    }

    private void ClearClip_Click(object sender, RoutedEventArgs e)
    {
        if (System.Windows.MessageBox.Show(this, T("ClipClearConfirm"), "Enigma Clip", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _clips.RemoveAll(entry => !entry.Pinned);
        RemoveMissingQueueEntries();
        UpdateClipStore();
    }

    private void RemoveMissingQueueEntries()
    {
        var remaining = _pasteQueue.Where(id => _clips.Any(entry => entry.Id == id)).ToArray();
        _pasteQueue.Clear();
        foreach (var id in remaining) _pasteQueue.Enqueue(id);
    }

    private void QueueClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipEntry entry && _pasteQueue.Count < 50) _pasteQueue.Enqueue(entry.Id);
        RefreshClips();
    }

    private void ClearQueue_Click(object sender, RoutedEventArgs e)
    {
        _pasteQueue.Clear();
        RefreshClips();
    }

    private async Task PasteNextAsync(IntPtr target)
    {
        if (_queuePasting || target == IntPtr.Zero || DesktopCapture.ProcessName(target) == "EnigmaControl") return;
        RemoveMissingQueueEntries();
        if (!_pasteQueue.TryPeek(out var id) || _clips.FirstOrDefault(entry => entry.Id == id) is not { } entry) return;
        _queuePasting = true;
        try
        {
            if (!await DeliverClipAsync(entry, target, false, requirePaste: true) ||
                !_pasteQueue.TryPeek(out var current) || current != id) return;
            _pasteQueue.Dequeue();
            RefreshClips();
        }
        finally { _queuePasting = false; }
    }

    private async void CopyClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipEntry entry) await DeliverClipAsync(entry, IntPtr.Zero, false);
    }

    private async void CopyPlainClip_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipEntry entry) await DeliverClipAsync(entry, IntPtr.Zero, true);
    }

    private void OpenClipLink_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipEntry { Kind: "Link" } entry &&
            Uri.TryCreate(entry.Text.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            OpenSettings(uri.AbsoluteUri);
    }

    private void OpenClipCapture_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is ClipEntry { CaptureFile: { } file } &&
            _captures.FirstOrDefault(item => item.File == file) is { } capture)
        {
            Navigate(SnapPage, NavSnap);
            SnapList.SelectedItem = capture;
        }
    }

    private async void ClipOcr_Click(object sender, RoutedEventArgs e)
    {
        if (ClipList.SelectedItem is not ClipEntry { Png: { } bytes } entry) return;
        var folder = Path.Combine(LocalWorkspace.Root, "Scratch");
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".png");
        try
        {
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(path, bytes);
            var result = await RecognizeImageAsync(path);
            if (!_clips.Contains(entry)) return;
            entry.Text = result;
            UpdateClipStore();
            if (!string.IsNullOrWhiteSpace(result)) PutClipboard(new DataObject(DataFormats.UnicodeText, result));
            ClipMessage.Text = T(result.Length == 0 ? "NoOcrText" : "ClipCopied");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
        { ClipMessage.Text = T("OcrUnavailable"); }
        finally { try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private string? FillTemplate(ClipEntry entry)
    {
        var names = Regex.Matches(entry.Text, @"\{([\p{L}\p{N}_-]{1,40})\}").Select(match => match.Groups[1].Value).Distinct().Take(20).ToArray();
        if (names.Length == 0) return entry.Text;
        var fields = names.Select(name => (Name: name, Box: new System.Windows.Controls.TextBox { MinHeight = 31, Margin = new Thickness(0, 3, 0, 8) })).ToArray();
        var content = new StackPanel { Margin = new Thickness(18) };
        foreach (var field in fields)
        {
            content.Children.Add(new TextBlock { Text = field.Name });
            content.Children.Add(field.Box);
        }
        var ok = new System.Windows.Controls.Button { Content = T("Apply"), IsDefault = true };
        content.Children.Add(ok);
        var dialog = new Window { Title = T("ClipTemplate"), Width = 415, Height = Math.Min(570, 114 + 58 * fields.Length),
            WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
            Background = (System.Windows.Media.Brush)FindResource("PanelBrush"), Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            Content = new ScrollViewer { Content = content } };
        dialog.Loaded += (_, _) => fields[0].Box.Focus();
        ok.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true) return null;
        var values = fields.ToDictionary(field => field.Name, field => field.Box.Text);
        return Regex.Replace(entry.Text, @"\{([\p{L}\p{N}_-]{1,40})\}", match => values.GetValueOrDefault(match.Groups[1].Value) ?? match.Value);
    }

    private async Task<bool> DeliverClipAsync(ClipEntry entry, IntPtr target, bool plain, bool requirePaste = false)
    {
        try
        {
            var data = new DataObject();
            if (entry.Kind == "Image" && !plain && entry.Png is { } png)
                data.SetImage(LocalWorkspace.Image(png));
            else
            {
                var text = entry.Template ? FillTemplate(entry) : entry.Text;
                if (string.IsNullOrEmpty(text)) return false;
                data.SetText(text);
                if (!plain && !entry.Template && entry.Rtf is { } rtf) data.SetData(DataFormats.Rtf, rtf);
            }
            PutClipboard(data);
            var sequence = GetClipboardSequenceNumber();
            ClipMessage.Text = T("ClipCopied");
            if (target == IntPtr.Zero || !DesktopCapture.IsWindow(target)) return !requirePaste;

            for (var i = 0; i < 15 && (GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0); i++)
                await Task.Delay(25);
            if (GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(0x11) < 0 || GetAsyncKeyState(0x12) < 0) return !requirePaste;
            if (DesktopCapture.GetForegroundWindow() != target) DesktopCapture.SetForegroundWindow(target);
            await Task.Delay(55);
            if (GetClipboardSequenceNumber() != sequence) return false;
            if (DesktopCapture.GetForegroundWindow() != target) return !requirePaste;
            KeyEvent(0x11, 0, 0, UIntPtr.Zero);
            KeyEvent(0x56, 0, 0, UIntPtr.Zero);
            KeyEvent(0x56, 0, 2, UIntPtr.Zero);
            KeyEvent(0x11, 0, 2, UIntPtr.Zero);
            return true;
        }
        catch (Exception error) when (error is ExternalException or IOException or ArgumentException or NotSupportedException)
        {
            ClipMessage.Text = T("ClipboardBusy");
            return false;
        }
    }

    private static void PutClipboard(DataObject data)
    {
        data.SetData(PrivateClipMarker, "1");
        Clipboard.SetDataObject(data, true);
    }

    private void ShowQuickClip(IntPtr target)
    {
        if (_quickClip is not null) { _quickClip.Activate(); return; }
        if (DesktopCapture.ProcessName(target) == "EnigmaControl") target = IntPtr.Zero;
        var search = new System.Windows.Controls.TextBox { MinHeight = 37, Margin = new Thickness(0, 0, 0, 10),
            Style = (Style)FindResource("DarkTextBox") };
        var list = new System.Windows.Controls.ListBox { ItemTemplate = (DataTemplate)FindResource("QuickClipCard"),
            Background = (System.Windows.Media.Brush)FindResource("BgBrush"),
            Foreground = (System.Windows.Media.Brush)FindResource("TextBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("LineBrush") };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var dock = new DockPanel { Margin = new Thickness(14) };
        var help = new TextBlock { Text = T("ClipQuickHelp"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(search, Dock.Top); DockPanel.SetDock(help, Dock.Bottom);
        dock.Children.Add(search); dock.Children.Add(help); dock.Children.Add(list);
        var window = new Window { Title = "Enigma Clip", Width = 550, Height = 390, Topmost = true, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = dock,
            Background = (System.Windows.Media.Brush)FindResource("PanelBrush"), Foreground = (System.Windows.Media.Brush)FindResource("TextBrush") };
        _quickClip = window;
        void Filter() { list.ItemsSource = SearchClips(search.Text).Take(70).ToArray(); list.SelectedIndex = list.Items.Count > 0 ? 0 : -1; }
        async Task Choose(bool plain) { if (list.SelectedItem is ClipEntry entry) { window.Close(); await DeliverClipAsync(entry, target, plain); } }
        search.TextChanged += (_, _) => Filter();
        window.Loaded += (_, _) => { Filter(); search.Focus(); };
        window.Closed += (_, _) => _quickClip = null;
        window.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; window.Close(); }
            else if (e.Key == Key.Enter) { e.Handled = true; await Choose(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); }
            else if (e.Key is Key.Up or Key.Down && list.Items.Count > 0)
            {
                e.Handled = true;
                list.SelectedIndex = Math.Clamp(list.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, list.Items.Count - 1);
                list.ScrollIntoView(list.SelectedItem);
            }
        };
        list.MouseDoubleClick += async (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && System.Windows.Controls.ItemsControl.ContainerFromElement(list, source) is System.Windows.Controls.ListBoxItem)
                await Choose(false);
        };
        window.Show();
        window.Activate();
    }

    private void ShowQuickClip_Click(object sender, RoutedEventArgs e) => ShowQuickClip(IntPtr.Zero);

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll", EntryPoint = "keybd_event")] private static extern void KeyEvent(byte key, byte scan, uint flags, UIntPtr extra);
}
