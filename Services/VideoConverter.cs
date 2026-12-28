using System.Collections.Concurrent;
using System.Globalization;

namespace SpotifyClone.Services;

/// <summary>
/// Makes copies of videos that the browser cannot play as they are: with another audio track, with the sound converted
/// to AAC or, when nothing else works, with the picture converted too. Copies are made one at a time and kept until the
/// cache is full, so each is only made once and can be watched from any point like any other video.
/// </summary>
public class VideoConverter
{
    private const int MaxWaiting = 10;

    public class Job
    {
        public double Progress { get; set; }
        public bool Failed { get; set; }
        public CancellationTokenSource Cancel { get; } = new();
    }

    private readonly Ffmpeg _ffmpeg;
    private readonly ILogger<VideoConverter> _logger;
    private readonly long _maxCacheBytes;
    private readonly SemaphoreSlim _oneAtATime = new(1);
    private readonly ConcurrentDictionary<string, Job> _jobs = new();

    public VideoConverter(Ffmpeg ffmpeg, IConfiguration configuration, ILogger<VideoConverter> logger)
    {
        _ffmpeg = ffmpeg;
        _logger = logger;
        _maxCacheBytes = configuration.GetValue("VideoCacheMaxGB", 50L) * 1024 * 1024 * 1024;
    }

    /// <summary>The finished copy, if there is one.</summary>
    public string? Find(string videoPath, int audio, bool convertVideo)
    {
        var path = PathFor(videoPath, audio, convertVideo);
        return File.Exists(path) ? path : null;
    }

    public Job? Status(string videoPath, int audio, bool convertVideo) =>
        _jobs.GetValueOrDefault(PathFor(videoPath, audio, convertVideo));

    private string PathFor(string videoPath, int audio, bool convertVideo) =>
        _ffmpeg.CachePath(videoPath, $"-a{audio}{(convertVideo ? "-v" : "")}.mp4");

    /// <summary>Starts making a copy, unless it exists or is on its way. Returns false when too many are waiting.</summary>
    public bool Start(string videoPath, MediaInfo info, int audio, bool convertVideo)
    {
        var target = PathFor(videoPath, audio, convertVideo);
        if (File.Exists(target)) return true;
        if (_jobs.TryGetValue(target, out var previous))
        {
            if (!previous.Failed) return true;
            _jobs.TryRemove(target, out _);
        }
        if (_jobs.Count(j => !j.Value.Failed) >= MaxWaiting) return false;

        var job = new Job();
        if (_jobs.TryAdd(target, job)) _ = Task.Run(() => ConvertAsync(videoPath, info, audio, convertVideo, target, job));
        return true;
    }

    public void Cancel(string videoPath, int audio, bool convertVideo) => Status(videoPath, audio, convertVideo)?.Cancel.Cancel();

    private async Task ConvertAsync(string videoPath, MediaInfo info, int audio, bool convertVideo, string target, Job job)
    {
        var draft = target + ".part";
        var entered = false;
        try
        {
            await _oneAtATime.WaitAsync(job.Cancel.Token);
            entered = true;
            var size = new FileInfo(videoPath).Length;
            MakeRoom(size);
            if (new DriveInfo(Path.GetFullPath(target)).AvailableFreeSpace < size + 1024L * 1024 * 1024)
                throw new IOException("There is not enough disk space.");

            var arguments = new List<string> { "-y", "-progress", "pipe:1", "-i", videoPath, "-map", $"0:{info.VideoIndex}" };
            if (audio < info.Audio.Count) arguments.AddRange(["-map", $"0:{info.Audio[audio].Index}"]);
            if (convertVideo)
                arguments.AddRange(["-c:v", "libx264", "-preset", "veryfast", "-crf", "22", "-pix_fmt", "yuv420p", "-vf", "scale=-2:'2*trunc(min(1080,ih)/2)'"]);
            else
            {
                arguments.AddRange(["-c:v", "copy"]);
                if (info.VideoCodec == "hevc") arguments.AddRange(["-tag:v", "hvc1"]); // the only name Safari accepts
            }
            arguments.AddRange(["-c:a", "aac", "-b:a", "192k", "-ac", "2", "-map_metadata", "-1", "-map_chapters", "-1", "-f", "mp4", draft]);

            await _ffmpeg.RunAsync("ffmpeg", arguments, job.Cancel.Token, line =>
            {
                if (info.Duration > 0 && line.StartsWith("out_time_us=") &&
                    double.TryParse(line["out_time_us=".Length..], NumberStyles.Float, CultureInfo.InvariantCulture, out var us))
                    job.Progress = Math.Clamp(us / 1e6 / info.Duration, 0, 0.99);
            });
            File.Move(draft, target, true);
            _jobs.TryRemove(target, out _);
        }
        catch (OperationCanceledException)
        {
            _jobs.TryRemove(target, out _);
        }
        catch (Exception e)
        {
            _logger.LogWarning("Could not convert {Path}: {Message}", videoPath, e.Message);
            job.Failed = true;
        }
        finally
        {
            if (entered) _oneAtATime.Release();
            try { File.Delete(draft); } catch { /* it is overwritten next time */ }
        }
    }

    /// <summary>Deletes the copies that were watched longest ago until the new one fits.</summary>
    private void MakeRoom(long needed)
    {
        var copies = new DirectoryInfo(_ffmpeg.CacheFolder).GetFiles("*.mp4").OrderBy(f => f.LastWriteTimeUtc).ToList();
        var total = copies.Sum(f => f.Length);
        foreach (var file in copies)
        {
            if (total + needed <= _maxCacheBytes) return;
            var length = file.Length;
            try { file.Delete(); total -= length; } catch (IOException) { /* being watched now */ }
        }
    }
}
