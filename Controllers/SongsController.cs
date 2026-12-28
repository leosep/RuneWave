using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SpotifyClone.Data;
using SpotifyClone.Models;
using SpotifyClone.Services;
using System.Security.Claims;
using Microsoft.Extensions.Logging;

namespace SpotifyClone.Controllers;

[Authorize]
public class SongsController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly MusicScannerService _scannerService;
    private readonly ILogger<SongsController> _logger;

    public SongsController(ApplicationDbContext context, MusicScannerService scannerService, ILogger<SongsController> logger)
    {
        _context = context;
        _scannerService = scannerService;
        _logger = logger;
    }

    private const int PageSize = 50;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(string search = "", string sort = "title", int page = 1)
    {
        page = Math.Clamp(page, 1, 100_000);
        var query = _context.SongsMatching(UserId, search).AsNoTracking();
        var totalSongs = await query.CountAsync();
        var songs = await Sorted(query, sort)
            .Skip((page - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync();

        ViewBag.Search = search;
        ViewBag.Sort = sort;
        ViewBag.CurrentPage = page;
        ViewBag.TotalSongs = totalSongs;
        ViewBag.HasMore = page * PageSize < totalSongs;

        return View(songs);
    }

    /// <summary>The whole list behind the Songs page, so playing it is not limited to the loaded rows.</summary>
    [HttpGet]
    public async Task<IActionResult> QueueJson(string search = "", string sort = "title")
    {
        var songs = await Sorted(_context.SongsMatching(UserId, search), sort)
            .Take(2000)
            .Select(s => new { s.Id, s.Title, s.Artist, s.Album, Art = s.AlbumArtUrl })
            .ToListAsync();
        return Json(songs);
    }

    private static IQueryable<Song> Sorted(IQueryable<Song> query, string sort) => sort switch
    {
        "artist" => query.OrderBy(s => s.Artist).ThenBy(s => s.Album).ThenBy(s => s.Title).ThenBy(s => s.Id),
        "album" => query.OrderBy(s => s.Album).ThenBy(s => s.Title).ThenBy(s => s.Id),
        "recent" => query.OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id),
        _ => query.OrderBy(s => s.Title).ThenBy(s => s.Id)
    };

    [HttpPost]
    public async Task<IActionResult> Scan()
    {
        var added = await _scannerService.ScanAndImportSongsAsync(UserId);
        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = added != null, added });
        }
        return RedirectToAction("Index");
    }

    public async Task<IActionResult> Play(int id)
    {
        var song = await _context.Songs.FindAsync(id);
        if (song == null || song.UserId != User.FindFirstValue(ClaimTypes.NameIdentifier))
        {
            return NotFound();
        }
        return View(song);
    }

    [HttpPost]
    public async Task<IActionResult> TrackPlay(int songId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        _logger.LogInformation("TrackPlay called for song {SongId} by user {UserId}", songId, userId);

        // Verify the song exists and belongs to the user
        var song = await _context.Songs.FindAsync(songId);
        if (song == null || song.UserId != userId)
        {
            _logger.LogWarning("TrackPlay failed: Song {SongId} not found or access denied for user {UserId}", songId, userId);
            return BadRequest("Song not found or access denied");
        }

        var history = new PlayedHistory
        {
            UserId = userId,
            SongId = songId
        };
        _context.PlayedHistories.Add(history);
        await _context.SaveChangesAsync();
        _logger.LogInformation("Added play history for song {SongId} by user {UserId}", songId, userId);
        return Ok();
    }

    public async Task<IActionResult> RecentlyPlayed()
    {
        return View(await _context.RecentlyPlayed(UserId, 50).AsNoTracking().ToListAsync());
    }

    [HttpGet]
    public async Task<IActionResult> FavoriteIds()
    {
        return Json(await _context.Favorites.Where(f => f.UserId == UserId).Select(f => f.SongId).ToListAsync());
    }

    [HttpPost]
    public async Task<IActionResult> ToggleFavorite(int songId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        _logger.LogInformation("ToggleFavorite called for song {SongId} by user {UserId}", songId, userId);

        if (string.IsNullOrEmpty(userId))
        {
            _logger.LogWarning("ToggleFavorite failed: User not authenticated");
            return BadRequest("User not authenticated");
        }

        // Verify the song exists and belongs to the user
        var song = await _context.Songs.FindAsync(songId);
        if (song == null)
        {
            _logger.LogWarning("ToggleFavorite failed: Song {SongId} not found", songId);
            return BadRequest($"Song with ID {songId} not found");
        }
        if (song.UserId != userId)
        {
            _logger.LogWarning("ToggleFavorite failed: Song {SongId} does not belong to user {UserId}", songId, userId);
            return BadRequest("Song does not belong to current user");
        }

        var existing = await _context.Favorites
            .FirstOrDefaultAsync(f => f.UserId == userId && f.SongId == songId);

        if (existing != null)
        {
            _context.Favorites.Remove(existing);
            _logger.LogInformation("Removed favorite for song {SongId} by user {UserId}", songId, userId);
        }
        else
        {
            _context.Favorites.Add(new Favorite { UserId = userId, SongId = songId });
            _logger.LogInformation("Added favorite for song {SongId} by user {UserId}", songId, userId);
        }

        await _context.SaveChangesAsync();
        return Json(new { success = true, favorite = existing == null });
    }

    public async Task<IActionResult> Favorites()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        _logger.LogInformation("Favorites called for user {UserId}", userId);

        var favorites = await _context.Favorites
            .Where(f => f.UserId == userId)
            .OrderByDescending(f => f.AddedAt)
            .Select(f => f.Song)
            .ToListAsync();

        _logger.LogInformation("Found {Count} favorite songs for user {UserId}", favorites.Count, userId);
        return View(favorites);
    }

    [HttpGet]
    public async Task<IActionResult> Stream(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var song = await _context.Songs.FindAsync(id);
        if (song == null || song.UserId != userId)
        {
            return NotFound();
        }

        if (!System.IO.File.Exists(song.FilePath))
        {
            return NotFound();
        }

        Response.Headers.CacheControl = "private";
        var stream = System.IO.File.OpenRead(song.FilePath);
        return File(stream, "audio/mpeg", enableRangeProcessing: true);
    }
}