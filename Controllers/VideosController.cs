using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SpotifyClone.Data;
using SpotifyClone.Models;
using SpotifyClone.Services;
using System.Security.Claims;

namespace SpotifyClone.Controllers;

[Authorize]
public class VideosController : Controller
{
    private const int PageSize = 48;
    private static readonly string[] BrowserAudio = ["aac", "mp3", "opus", "vorbis", "flac"];
    private static readonly string[] BrowserVideo = ["h264", "vp8", "vp9", "av1", "theora"];

    private readonly ApplicationDbContext _context;
    private readonly VideoScannerService _scannerService;
    private readonly Ffmpeg _ffmpeg;
    private readonly VideoConverter _converter;

    public VideosController(ApplicationDbContext context, VideoScannerService scannerService, Ffmpeg ffmpeg, VideoConverter converter)
    {
        _context = context;
        _scannerService = scannerService;
        _ffmpeg = ffmpeg;
        _converter = converter;
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(string search = "", string sort = "title", int page = 1)
    {
        page = Math.Clamp(page, 1, 100_000);
        var query = _context.VideosMatching(UserId, search).AsNoTracking();
        var total = await query.CountAsync();

        ViewBag.Search = search;
        ViewBag.Sort = sort;
        ViewBag.CurrentPage = page;
        ViewBag.Total = total;
        ViewBag.HasMore = page * PageSize < total;
        ViewBag.Started = page == 1 && string.IsNullOrWhiteSpace(search)
            ? await query.Where(v => v.PositionSeconds > 0).OrderByDescending(v => v.LastWatchedAt).Take(12).ToListAsync()
            : new List<Video>();

        return View(await Sorted(query, sort).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync());
    }

    /// <summary>The whole list behind the Videos page, so playing it is not limited to the loaded cards.</summary>
    [HttpGet]
    public async Task<IActionResult> QueueJson(string search = "", string sort = "title")
    {
        var videos = await Sorted(_context.VideosMatching(UserId, search), sort)
            .Take(2000)
            .Select(v => new { v.Id, Kind = "video", v.Title, Art = "/Videos/Poster/" + v.Id })
            .ToListAsync();
        return Json(videos);
    }

    private static IQueryable<Video> Sorted(IQueryable<Video> query, string sort) => sort == "recent"
        ? query.OrderByDescending(v => v.AddedAt).ThenByDescending(v => v.Id)
        : query.OrderBy(v => v.Title).ThenBy(v => v.Id);

    public async Task<IActionResult> Play(int id)
    {
        var video = await FindAsync(id);
        return video == null ? NotFound() : View(video);
    }

    /// <summary>What the player needs before it can start a video.</summary>
    [HttpGet]
    public async Task<IActionResult> Info(int id)
    {
        var video = await FindAsync(id);
        if (video == null) return NotFound();

        var info = await _ffmpeg.ProbeAsync(video.FilePath);
        var model = new VideoInfo { Position = video.PositionSeconds, CanConvert = info != null };
        model.Subtitles.AddRange(VideoFiles.Subtitles(video.FilePath).Select((s, i) => new VideoSubtitle($"f{i}", s.Label, s.Language)));
        if (info != null)
        {
            model.Subtitles.AddRange(info.Subtitles.Select(s => new VideoSubtitle($"t{s.Index}", s.Label, s.Language)));
            model.Audio.AddRange(info.Audio.Select(a => a.Label));
            var firstAudio = info.Audio.FirstOrDefault()?.Codec;
            model.Problem = !VideoScannerService.ContentTypes.ContainsKey(Path.GetExtension(video.FilePath)) ? "format"
                : firstAudio != null && !BrowserAudio.Contains(firstAudio) ? firstAudio.ToUpperInvariant() : null;
            // Browsers show H.264 only in 8 bits; HEVC depends on the device, so the page asks the browser.
            var tenBits = info.PixelFormat.Contains("10");
            model.Picture = info.VideoCodec == "hevc" ? $"video/mp4; codecs=\"hvc1.{(tenBits ? "2.4" : "1.6")}.L120.90\""
                : BrowserVideo.Contains(info.VideoCodec) && !(info.VideoCodec == "h264" && info.PixelFormat is not ("yuv420p" or "yuvj420p")) ? "yes" : "no";
        }
        return Json(model);
    }

    [HttpPost]
    public async Task<IActionResult> Scan()
    {
        var added = await _scannerService.ScanAndImportVideosAsync(UserId);
        return Json(new { success = added != null, added });
    }

    /// <summary>Sends the file in the pieces the browser asks for, so it can start at once and jump to any point.</summary>
    [HttpGet]
    public async Task<IActionResult> Stream(int id)
    {
        var video = await FindAsync(id);
        if (video == null || !System.IO.File.Exists(video.FilePath) ||
            !VideoScannerService.ContentTypes.TryGetValue(Path.GetExtension(video.FilePath), out var contentType))
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "private";
        return PhysicalFile(video.FilePath, contentType, enableRangeProcessing: true);
    }

    [HttpGet]
    public async Task<IActionResult> Poster(int id)
    {
        var video = await FindAsync(id);
        if (video == null || !System.IO.File.Exists(video.FilePath)) return NotFound();
        var path = VideoFiles.Poster(video.FilePath) ?? await _ffmpeg.FrameAsync(video.FilePath);
        if (path == null) return NotFound();

        Response.Headers.CacheControl = "private, max-age=3600";
        return PhysicalFile(Path.GetFullPath(path), Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => "image/jpeg"
        });
    }

    /// <summary>A subtitle track: "f0" is the first file next to the video, "t3" is track 3 inside it.</summary>
    [HttpGet]
    public async Task<IActionResult> Subtitle(int id, string track)
    {
        var video = await FindAsync(id);
        if (video == null || track is not { Length: > 1 } || !int.TryParse(track.AsSpan(1), out var number)) return NotFound();

        var text = track[0] switch
        {
            'f' when VideoFiles.Subtitles(video.FilePath).ElementAtOrDefault(number) is { } file => await VideoFiles.ReadAsVttAsync(file.Path),
            't' => await _ffmpeg.SubtitleAsync(video.FilePath, number),
            _ => null
        };
        return text == null ? NotFound() : Content(text, "text/vtt; charset=utf-8");
    }

    [HttpPost]
    public async Task<IActionResult> Progress(int id, int position, bool finished = false)
    {
        var changed = await _context.Videos.Where(v => v.Id == id && v.UserId == UserId).ExecuteUpdateAsync(set => set
            .SetProperty(v => v.PositionSeconds, finished ? 0 : Math.Max(0, position))
            .SetProperty(v => v.Watched, v => finished || v.Watched)
            .SetProperty(v => v.LastWatchedAt, DateTime.UtcNow));
        return changed == 0 ? NotFound() : Json(new { success = true });
    }

    [HttpPost]
    public async Task<IActionResult> SetWatched(int id, bool watched)
    {
        var changed = await _context.Videos.Where(v => v.Id == id && v.UserId == UserId).ExecuteUpdateAsync(set => set
            .SetProperty(v => v.PositionSeconds, 0)
            .SetProperty(v => v.Watched, watched));
        return changed == 0 ? NotFound() : Json(new { success = true });
    }

    // ---------- Converted copies ----------

    [HttpGet]
    public async Task<IActionResult> Converted(int id, int audio, bool picture)
    {
        var video = await FindAsync(id);
        var path = video != null && System.IO.File.Exists(video.FilePath) ? _converter.Find(video.FilePath, audio, picture) : null;
        if (path == null) return NotFound();

        Response.Headers.CacheControl = "private";
        return PhysicalFile(Path.GetFullPath(path), "video/mp4", enableRangeProcessing: true);
    }

    [HttpGet]
    public async Task<IActionResult> ConversionStatus(int id, int audio, bool picture)
    {
        var video = await FindAsync(id);
        if (video == null || !System.IO.File.Exists(video.FilePath)) return NotFound();
        if (_converter.Find(video.FilePath, audio, picture) is { } copy)
        {
            // The date tells which copies are still in use when space runs out.
            try { System.IO.File.SetLastWriteTimeUtc(copy, DateTime.UtcNow); } catch (IOException) { }
            return Json(new { state = "ready" });
        }
        var job = _converter.Status(video.FilePath, audio, picture);
        return Json(new { state = job == null ? "none" : job.Failed ? "failed" : "working", progress = job?.Progress ?? 0 });
    }

    [HttpPost]
    public async Task<IActionResult> Convert(int id, int audio, bool picture)
    {
        var video = await FindAsync(id);
        if (video == null || await _ffmpeg.ProbeAsync(video.FilePath) is not { } info || audio < 0 || (audio > 0 && audio >= info.Audio.Count))
        {
            return Json(new { success = false, message = "This video can't be converted." });
        }
        return _converter.Start(video.FilePath, info, audio, picture)
            ? Json(new { success = true })
            : Json(new { success = false, message = "Too many videos are being converted. Try again later." });
    }

    [HttpPost]
    public async Task<IActionResult> CancelConversion(int id, int audio, bool picture)
    {
        var video = await FindAsync(id);
        if (video == null || !System.IO.File.Exists(video.FilePath)) return NotFound();
        _converter.Cancel(video.FilePath, audio, picture);
        return Json(new { success = true });
    }

    private Task<Video?> FindAsync(int id) =>
        _context.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.UserId == UserId);
}
