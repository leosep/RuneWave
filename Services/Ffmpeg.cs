using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace SpotifyClone.Services;

public record AudioTrack(int Index, string Codec, string Label);
public record SubtitleTrack(int Index, string Label, string Language);
public record MediaInfo(int VideoIndex, string VideoCodec, string PixelFormat, double Duration,
    List<AudioTrack> Audio, List<SubtitleTrack> Subtitles);

/// <summary>
/// Reads what is inside a video, and takes frames and subtitles out of it, with FFmpeg. FFmpeg is optional: without it
/// these methods return nothing and videos are played as they are. What it produces is kept in <see cref="CacheFolder"/>.
/// </summary>
public class Ffmpeg
{
    private static readonly string[] TextSubtitles = ["subrip", "ass", "ssa", "mov_text", "webvtt", "text"];

    private readonly string _folder;
    private readonly IMemoryCache _memory;
    private readonly ILogger<Ffmpeg> _logger;
    private readonly CancellationToken _stopping;
    private readonly Lazy<bool> _available;
    private readonly SemaphoreSlim _frames = new(2);
    private readonly ConcurrentDictionary<string, Lazy<Task>> _extractions = new();

    public Ffmpeg(IConfiguration configuration, IMemoryCache memory, ILogger<Ffmpeg> logger, IHostApplicationLifetime lifetime)
    {
        _folder = configuration["FfmpegFolder"] ?? "";
        _memory = memory;
        _logger = logger;
        _stopping = lifetime.ApplicationStopping;
        CacheFolder = configuration["VideoCacheFolder"] is { Length: > 0 } folder ? folder : Path.Combine(Path.GetTempPath(), "RuneWave");
        _available = new Lazy<bool>(IsInstalled);
    }

    public string CacheFolder { get; }

    public bool Available => _available.Value;

    private bool IsInstalled()
    {
        try
        {
            foreach (var tool in new[] { "ffmpeg", "ffprobe" })
            {
                using var process = Process.Start(new ProcessStartInfo(Path.Combine(_folder, tool), "-version")
                    { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) return false;
            }
            Directory.CreateDirectory(CacheFolder);
            return true;
        }
        catch (Exception e)
        {
            _logger.LogWarning("FFmpeg is not available ({Message}). Videos will be played without conversion.", e.Message);
            return false;
        }
    }

    /// <summary>Where something made from a video is kept. The name changes when the file does.</summary>
    public string CachePath(string videoPath, string suffix)
    {
        var file = new FileInfo(videoPath);
        var id = $"{videoPath.ToLowerInvariant()}|{file.Length}|{file.LastWriteTimeUtc.Ticks}";
        return Path.Combine(CacheFolder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..24] + suffix);
    }

    /// <summary>Runs one of the tools to its end. Reads only local files, whatever the video asks for.</summary>
    public async Task<string> RunAsync(string tool, IEnumerable<string> arguments, CancellationToken token, Action<string>? onLine = null)
    {
        var start = new ProcessStartInfo(Path.Combine(_folder, tool))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        if (tool == "ffmpeg") start.ArgumentList.Add("-nostdin");
        foreach (var a in new[] { "-v", "error", "-protocol_whitelist", "file,pipe" }.Concat(arguments)) start.ArgumentList.Add(a);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stopping);
        using var process = Process.Start(start)!;
        await using var kill = linked.Token.Register(() => { try { process.Kill(true); } catch { /* already finished */ } });
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* already finished, or not allowed */ }

        var errors = process.StandardError.ReadToEndAsync();
        var output = new StringBuilder();
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (onLine != null) onLine(line); else output.AppendLine(line);
        }
        await process.WaitForExitAsync();
        linked.Token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0)
        {
            var text = await errors;
            throw new InvalidOperationException($"{tool} failed: {text[..Math.Min(text.Length, 1000)]}");
        }
        return output.ToString();
    }

    /// <summary>The tracks inside a video, or null if it cannot be read.</summary>
    public async Task<MediaInfo?> ProbeAsync(string videoPath)
    {
        if (!Available || !File.Exists(videoPath)) return null;
        var key = "probe:" + CachePath(videoPath, "");
        if (_memory.TryGetValue(key, out MediaInfo? known)) return known;

        MediaInfo? info = null;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var json = await RunAsync("ffprobe", ["-print_format", "json", "-show_streams", "-show_format", videoPath], limit.Token);
            info = Parse(json);
        }
        catch (Exception e) when (!_stopping.IsCancellationRequested)
        {
            _logger.LogWarning("Could not read {Path}: {Message}", videoPath, e.Message);
        }
        return _memory.Set(key, info, TimeSpan.FromHours(1));
    }

    private static MediaInfo? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        MediaInfo? info = null;
        var audio = new List<AudioTrack>();
        var subtitles = new List<SubtitleTrack>();
        static string Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.ToString() : "";

        var duration = document.RootElement.TryGetProperty("format", out var format) &&
            double.TryParse(Text(format, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;

        foreach (var s in document.RootElement.GetProperty("streams").EnumerateArray())
        {
            var index = s.GetProperty("index").GetInt32();
            var codec = Text(s, "codec_name");
            var tags = s.TryGetProperty("tags", out var t) ? t : default;
            var hasTags = tags.ValueKind == JsonValueKind.Object;
            var (language, code) = VideoFiles.DescribeLanguage(hasTags ? Text(tags, "language") : "");
            var title = hasTags ? Text(tags, "title") : "";
            var isCover = s.TryGetProperty("disposition", out var p) && Text(p, "attached_pic") == "1";

            switch (Text(s, "codec_type"))
            {
                case "video" when !isCover && info == null:
                    info = new MediaInfo(index, codec, Text(s, "pix_fmt"), duration, audio, subtitles);
                    break;
                case "audio":
                    var name = code != "" ? language : $"Track {audio.Count + 1}";
                    audio.Add(new AudioTrack(index, codec, title != "" && title != name ? $"{name} – {title}" : name));
                    break;
                case "subtitle" when TextSubtitles.Contains(codec):
                    subtitles.Add(new SubtitleTrack(index, title != "" && title != language ? $"{language} – {title}" : language, code));
                    break;
            }
        }
        return info;
    }

    /// <summary>A picture taken from the video itself, or null.</summary>
    public async Task<string?> FrameAsync(string videoPath)
    {
        if (!Available) return null;
        var path = CachePath(videoPath, ".jpg");
        if (!File.Exists(path))
        {
            await _frames.WaitAsync();
            try
            {
                if (!File.Exists(path) && await ProbeAsync(videoPath) is { } info)
                {
                    var at = (info.Duration * 0.1).ToString("0.###", CultureInfo.InvariantCulture);
                    var draft = path + "." + Guid.NewGuid().ToString("N");
                    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    await RunAsync("ffmpeg", ["-ss", at, "-i", videoPath, "-map", $"0:{info.VideoIndex}", "-frames:v", "1",
                        "-vf", "scale=640:-2", "-pix_fmt", "yuvj420p", "-c:v", "mjpeg", "-f", "mjpeg", draft], limit.Token);
                    File.Move(draft, path, true);
                }
            }
            catch (Exception e)
            {
                _logger.LogWarning("No picture for {Path}: {Message}", videoPath, e.Message);
                if (!_stopping.IsCancellationRequested) await File.WriteAllBytesAsync(path, []); // do not try again on every visit
            }
            finally
            {
                _frames.Release();
            }
        }
        return File.Exists(path) && new FileInfo(path).Length > 0 ? path : null;
    }

    /// <summary>
    /// A subtitle track from inside the video, as WebVTT. The whole file has to be read, which takes a while with a long
    /// movie, so every track is taken out at once and the work goes on if the viewer leaves.
    /// </summary>
    public async Task<string?> SubtitleAsync(string videoPath, int index)
    {
        if (await ProbeAsync(videoPath) is not { } info || info.Subtitles.All(s => s.Index != index)) return null;
        var path = CachePath(videoPath, $"-{index}.vtt");
        if (!File.Exists(path))
        {
            var key = CachePath(videoPath, "");
            try
            {
                await _extractions.GetOrAdd(key, _ => new Lazy<Task>(() => ExtractAsync(videoPath, info))).Value;
            }
            catch (Exception e)
            {
                _logger.LogWarning("No subtitles from {Path}: {Message}", videoPath, e.Message);
                return null;
            }
            finally
            {
                _extractions.TryRemove(key, out _);
            }
        }
        return File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
    }

    private async Task ExtractAsync(string videoPath, MediaInfo info)
    {
        var arguments = new List<string> { "-y", "-i", videoPath };
        foreach (var s in info.Subtitles) arguments.AddRange(["-map", $"0:{s.Index}", "-f", "webvtt", CachePath(videoPath, $"-{s.Index}.vtt.part")]);
        await RunAsync("ffmpeg", arguments, CancellationToken.None);
        foreach (var s in info.Subtitles) File.Move(CachePath(videoPath, $"-{s.Index}.vtt.part"), CachePath(videoPath, $"-{s.Index}.vtt"), true);
    }
}
