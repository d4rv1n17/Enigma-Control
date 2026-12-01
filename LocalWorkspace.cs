using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace EnigmaControl;

internal static class LocalWorkspace
{
    internal static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EnigmaControl");
    internal static readonly string Captures = Path.Combine(Root, "Captures");
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    internal static T Load<T>(string file, T fallback)
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), Json) ?? fallback; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return fallback; }
    }

    internal static void Write(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".new";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, path, overwrite: true);
    }

    internal static BitmapImage Image(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return Decode(stream);
    }

    internal static BitmapImage Image(string path)
    {
        using var stream = File.OpenRead(path);
        return Decode(stream);
    }

    private static BitmapImage Decode(Stream stream)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static byte[] Png(BitmapSource source)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        png.Save(stream);
        return stream.ToArray();
    }
}

internal sealed class ClipEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "Text";
    public string Text { get; set; } = "";
    public string? Rtf { get; set; }
    public byte[]? Png { get; set; }
    public string? CaptureFile { get; set; }
    public string Source { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
    public bool Template { get; set; }
    public DateTimeOffset Copied { get; set; } = DateTimeOffset.Now;
    [JsonIgnore] public string Caption => Title.Length > 0 ? Title : Kind == "Image" ? UiLanguage.T("ClipImage") : Text;
    [JsonIgnore] public string Summary => $"{UiLanguage.T(Kind switch { "Image" => "ClipImage", "Link" => "ClipLink", _ => "ClipText" })} · {Source} · {Copied.LocalDateTime:g}";
}

internal sealed class CaptureEntry
{
    public string File { get; set; } = "";
    public string Source { get; set; } = "";
    public string Ocr { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.Now;
    public List<double> Markers { get; set; } = [];
    [JsonIgnore] public string Caption => Path.GetFileName(File);
    [JsonIgnore] public string Summary => $"{Created.LocalDateTime:g} · {Source}";
    [JsonIgnore] public bool IsVideo => File.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
    [JsonIgnore] public string FullPath => Path.Combine(LocalWorkspace.Captures, Path.GetFileName(File));
}

internal static class ClipboardVault
{
    private static readonly string VaultPath = Path.Combine(LocalWorkspace.Root, "clip.dat");

    public static List<ClipEntry> Load()
    {
        try { return JsonSerializer.Deserialize<List<ClipEntry>>(Protect(File.ReadAllBytes(VaultPath), false)) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or System.ComponentModel.Win32Exception) { return []; }
    }

    public static void Save(List<ClipEntry> entries) =>
        LocalWorkspace.Write(VaultPath, Protect(JsonSerializer.SerializeToUtf8Bytes(entries), true));

    private static byte[] Protect(byte[] bytes, bool encrypt)
    {
        var local = Marshal.AllocHGlobal(bytes.Length);
        Blob output = default;
        try
        {
            Marshal.Copy(bytes, 0, local, bytes.Length);
            var input = new Blob { Length = bytes.Length, Pointer = local };
            var ok = encrypt
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            var result = new byte[output.Length];
            Marshal.Copy(output.Pointer, result, 0, result.Length);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(local);
            if (output.Pointer != IntPtr.Zero) LocalFree(output.Pointer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Length; public IntPtr Pointer; }
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref Blob input, string? description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
