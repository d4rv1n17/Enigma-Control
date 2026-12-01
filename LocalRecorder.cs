using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Drawing = System.Drawing;

namespace EnigmaControl;

internal sealed class LocalRecorder : IDisposable
{
    private readonly string _encoder;
    private readonly string _output;
    private readonly Process _process;
    private readonly Task<string> _diagnostics;
    private readonly Stopwatch _time = Stopwatch.StartNew();
    private readonly string? _segments;
    private readonly SystemAudioPipe? _systemAudio;
    private readonly int _replaySegments;
    public bool Replay => _segments is not null;
    public bool Exited => _process.HasExited;
    public TimeSpan Elapsed => _time.Elapsed;
    public int ReplaySeconds => _replaySegments * 2;

    private LocalRecorder(string encoder, Process process, string output, string? segments, SystemAudioPipe? systemAudio, int replaySegments)
    {
        _encoder = encoder;
        _process = process;
        _output = output;
        _segments = segments;
        _systemAudio = systemAudio;
        _replaySegments = replaySegments;
        _diagnostics = ReadDiagnostics(process.StandardError);
    }

    public static string? FindEncoder()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe");
        if (File.Exists(bundled)) return bundled;
        foreach (var folder in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = folder.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var candidate = Path.Combine(directory, "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static async Task<LocalRecorder> StartAsync(string encoder, Drawing.Rectangle bounds, string output, bool replay,
        IEnumerable<string?> audio, RecordingOptions settings)
    {
        settings = settings.Normalize();
        var width = bounds.Width & ~1;
        var height = bounds.Height & ~1;
        if (width < 2 || height < 2) throw new ArgumentException("Capture area is too small.", nameof(bounds));
        var devices = audio.OfType<string>().Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        SystemAudioPipe? systemAudio = null;
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-thread_queue_size", "64", "-f", "gdigrab", "-framerate", settings.Fps.ToString(CultureInfo.InvariantCulture),
            "-offset_x", bounds.X.ToString(CultureInfo.InvariantCulture), "-offset_y", bounds.Y.ToString(CultureInfo.InvariantCulture),
            "-video_size", $"{width}x{height}", "-draw_mouse", settings.Cursor ? "1" : "0", "-i", "desktop"
        };
        if (devices.Contains(SystemAudioPipe.Selector)) systemAudio = await SystemAudioPipe.OpenAsync();
        foreach (var device in devices)
        {
            if (device == SystemAudioPipe.Selector && systemAudio is not null)
            {
                var format = systemAudio.Format;
                args.AddRange(["-thread_queue_size", "128", "-f", format.EncoderFormat,
                    "-ar", format.Rate.ToString(CultureInfo.InvariantCulture), "-ac", format.Channels.ToString(CultureInfo.InvariantCulture),
                    "-i", systemAudio.PipePath]);
            }
            else args.AddRange(["-thread_queue_size", "128", "-f", "dshow", "-i", $"audio={device}"]);
        }
        if (devices.Length == 2)
            args.AddRange(["-filter_complex", "[1:a][2:a]amix=inputs=2:duration=longest[a]", "-map", "0:v", "-map", "[a]"]);
        else
        {
            args.AddRange(["-map", "0:v"]);
            if (devices.Length == 1) args.AddRange(["-map", "1:a"]);
        }

        var outputSize = OutputSize(width, height, settings.Height);
        if (outputSize.Width != width || outputSize.Height != height)
            args.AddRange(["-vf", $"scale={outputSize.Width}:{outputSize.Height}:flags=bicubic"]);
        args.AddRange(["-c:v", "libx264", "-preset", settings.Speed, "-crf", settings.Crf.ToString(CultureInfo.InvariantCulture),
            "-pix_fmt", "yuv420p", "-g", (settings.Fps * 2).ToString(CultureInfo.InvariantCulture), "-sc_threshold", "0"]);
        if (devices.Length > 0) args.AddRange(["-c:a", "aac", "-b:a", "160k"]);
        string? segments = null;
        try
        {
            if (replay)
            {
                segments = Path.Combine(LocalWorkspace.Root, "Replay", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(segments);
                args.AddRange(["-f", "segment", "-segment_time", "2", "-reset_timestamps", "1", Path.Combine(segments, "%09d.mp4")]);
            }
            else args.AddRange(["-movflags", "+frag_keyframe+empty_moov+default_base_moof", output]);
            return new LocalRecorder(encoder, StartProcess(encoder, args, interactive: true), output, segments, systemAudio,
                (settings.ReplaySeconds + 1) / 2);
        }
        catch
        {
            systemAudio?.Dispose();
            if (segments is not null) TryRemoveDirectory(segments);
            throw;
        }
    }

    internal static Drawing.Size OutputSize(int width, int height, int limit) => limit > 0 && height > limit
        ? new(Math.Max(2, ((int)Math.Round(width * (double)limit / height)) & ~1), limit & ~1)
        : new(width, height);

    public void PruneReplay()
    {
        if (_segments is null) return;
        try
        {
            foreach (var file in SegmentFiles().SkipLast(_replaySegments + 2)) File.Delete(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async Task SaveReplayAsync(string destination)
    {
        if (_segments is null) throw new InvalidOperationException();
        // Wait for the segment containing the click, so a recent bug isn't lost at the cut.
        var current = SegmentFiles().LastOrDefault();
        if (current is not null)
        {
            var deadline = Stopwatch.StartNew();
            while (!Exited && deadline.Elapsed < TimeSpan.FromSeconds(3) && SegmentFiles().LastOrDefault() == current)
                await Task.Delay(100);
        }
        var segments = SegmentFiles();
        var files = (Exited && _process.ExitCode == 0 ? segments : segments.SkipLast(1)).TakeLast(_replaySegments).ToArray();
        if (files.Length == 0) throw new InvalidOperationException("Wait a few seconds for the first replay segment.");
        var manifest = Path.Combine(_segments, Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            await File.WriteAllLinesAsync(manifest, files.Select(file => "file '" + Path.GetFileName(file) + "'"));
            await RunAsync(_encoder, ["-hide_banner", "-loglevel", "error", "-y", "-f", "concat", "-safe", "1", "-i", manifest,
                "-map", "0", "-c", "copy", "-movflags", "+faststart", destination]);
        }
        finally { File.Delete(manifest); }
    }

    private IEnumerable<string> SegmentFiles() =>
        Directory.EnumerateFiles(_segments!, "*.mp4").OrderBy(file => file, StringComparer.Ordinal);

    public async Task StopAsync()
    {
        if (!_process.HasExited)
        {
            try { await _process.StandardInput.WriteLineAsync("q"); await _process.StandardInput.FlushAsync(); }
            catch (IOException) { }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            try { await _process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }
        }
        var diagnostics = await _diagnostics;
        if (_process.ExitCode != 0 && (Replay || !File.Exists(_output) || new FileInfo(_output).Length < 1024))
            throw new InvalidOperationException(diagnostics.Trim());
    }

    public static async Task<string[]> GetInputsAsync(string encoder)
    {
        using var process = StartProcess(encoder, ["-hide_banner", "-list_devices", "true", "-f", "dshow", "-i", "dummy"]);
        var text = await ReadDiagnostics(process.StandardError);
        await process.WaitForExitAsync();
        return Regex.Matches(text, "\"([^\"]+)\" \\(audio\\)").Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    public static Task TrimAsync(string encoder, string input, string output, double start, double duration) =>
        RunAsync(encoder, ["-hide_banner", "-loglevel", "error", "-y", "-ss", start.ToString(CultureInfo.InvariantCulture),
            "-i", input, "-t", duration.ToString(CultureInfo.InvariantCulture), "-map", "0:v:0", "-map", "0:a?",
            "-c:v", "libx264", "-preset", "veryfast", "-c:a", "aac", "-movflags", "+faststart", output]);

    private static async Task RunAsync(string encoder, IEnumerable<string> args)
    {
        using var process = StartProcess(encoder, args);
        var diagnostics = await ReadDiagnostics(process.StandardError);
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException(diagnostics.Trim());
    }

    private static Process StartProcess(string encoder, IEnumerable<string> args, bool interactive = false)
    {
        var info = new ProcessStartInfo(encoder) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardInput = interactive };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not start.");
    }

    private static async Task<string> ReadDiagnostics(StreamReader reader)
    {
        var lines = new Queue<string>();
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            lines.Enqueue(line);
            if (lines.Count > 160) lines.Dequeue();
        }
        return string.Join(Environment.NewLine, lines);
    }

    public void Dispose()
    {
        if (!_process.HasExited) _process.Kill(entireProcessTree: true);
        _process.Dispose();
        _systemAudio?.Dispose();
        if (_segments is not null) TryRemoveDirectory(_segments);
    }

    public static void CleanOldReplayBuffers()
    {
        var root = Path.Combine(LocalWorkspace.Root, "Replay");
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(root))
                if (Guid.TryParseExact(Path.GetFileName(folder), "N", out _) &&
                    !File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                    TryRemoveDirectory(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryRemoveDirectory(string folder)
    {
        // Each replay owns a fresh directory with generated names only.
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder)) File.Delete(file);
            Directory.Delete(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
