using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SpotifyClone.Data;
using SpotifyClone.Models;
using SpotifyClone.Services;
using System.Security.Claims;

namespace SpotifyClone.Controllers;

[Authorize]
public class PlaylistsController : Controller
{
    private const int MaxNameLength = 100;

    private readonly ApplicationDbContext _context;

    public PlaylistsController(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<IActionResult> Index()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlists = await _context.PlaylistsWithSongs(userId!)
            .OrderBy(p => p.Name).ThenBy(p => p.Id)
            .ToListAsync();
        return View(playlists);
    }

    [HttpGet]
    public IActionResult Create()
    {
        return View();
    }

    [HttpPost]
    public async Task<IActionResult> Create(string name)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        name = name?.Trim() ?? "";
        if (name.Length == 0)
        {
            return BadRequest("Playlist name is required");
        }
        if (name.Length > MaxNameLength)
        {
            return BadRequest("Playlist name is too long");
        }
        var playlist = new Playlist
        {
            Name = name,
            UserId = userId
        };
        _context.Playlists.Add(playlist);
        await _context.SaveChangesAsync();

        // Check if this is an AJAX request
        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = true, id = playlist.Id, name = playlist.Name });
        }

        return RedirectToAction("Index");
    }

    public async Task<IActionResult> ListJson()
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlists = await _context.Playlists
            .Where(p => p.UserId == userId)
            .OrderBy(p => p.Name)
            .Select(p => new
            {
                p.Id,
                p.Name,
                Count = p.PlaylistSongs.Count,
                Art = p.PlaylistSongs.OrderBy(ps => ps.Id)
                    .Where(ps => ps.Song.AlbumArtUrl != null && ps.Song.AlbumArtUrl != "")
                    .Select(ps => ps.Song.AlbumArtUrl).FirstOrDefault()
            })
            .ToListAsync();
        return Json(playlists);
    }

    [HttpPost]
    public async Task<IActionResult> AddSong(int playlistId, int songId)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlist = await _context.Playlists.FindAsync(playlistId);
        if (playlist == null || playlist.UserId != userId)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = false, message = "Playlist not found" });
            }
            return NotFound();
        }
        var song = await _context.Songs.FindAsync(songId);
        if (song == null || song.UserId != userId)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = false, message = "Song not found" });
            }
            return NotFound();
        }

        // Check if song is already in playlist
        var existing = await _context.PlaylistSongs
            .FirstOrDefaultAsync(ps => ps.PlaylistId == playlistId && ps.SongId == songId);
        if (existing != null)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = false, message = "Song is already in this playlist" });
            }
            return BadRequest("Song is already in this playlist");
        }

        var playlistSong = new PlaylistSong
        {
            PlaylistId = playlistId,
            SongId = songId
        };
        _context.PlaylistSongs.Add(playlistSong);
        await _context.SaveChangesAsync();

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = true, message = "Song added to playlist" });
        }

        return RedirectToAction("Index");
    }

    public async Task<IActionResult> Details(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlist = await _context.Playlists
            .Include(p => p.PlaylistSongs)
            .ThenInclude(ps => ps.Song)
            .FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);
        if (playlist == null)
        {
            return NotFound();
        }

        ViewBag.AvailableSongs = await AvailableSongs(id, userId!, null).ToListAsync();

        return View(playlist);
    }

    private IQueryable<Song> AvailableSongs(int playlistId, string userId, string? search) =>
        _context.SongsMatching(userId, search)
            .Where(s => !_context.PlaylistSongs.Any(ps => ps.PlaylistId == playlistId && ps.SongId == s.Id))
            .OrderBy(s => s.Title).ThenBy(s => s.Id)
            .Take(10);

    /// <summary>Songs that can still be added to a playlist, as an HTML fragment.</summary>
    [HttpGet]
    public async Task<IActionResult> Suggestions(int id, string? q)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return PartialView("_Suggestions", await AvailableSongs(id, userId!, q).ToListAsync());
    }

    [HttpGet]
    public async Task<IActionResult> SongsJson(int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var songs = await _context.PlaylistSongs
            .Where(ps => ps.PlaylistId == id && ps.Playlist.UserId == userId)
            .OrderBy(ps => ps.Id)
            .Select(ps => new { ps.Song.Id, ps.Song.Title, ps.Song.Artist, ps.Song.Album, Art = ps.Song.AlbumArtUrl })
            .ToListAsync();
        return Json(songs);
    }

    [HttpPost]
    public async Task<IActionResult> Rename(int id, string name)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlist = await _context.Playlists.FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);
        if (playlist == null)
        {
            return Json(new { success = false, message = "Playlist not found" });
        }
        if (string.IsNullOrWhiteSpace(name))
        {
            return Json(new { success = false, message = "Playlist name is required" });
        }
        if (name.Trim().Length > MaxNameLength)
        {
            return Json(new { success = false, message = "Playlist name is too long" });
        }

        playlist.Name = name.Trim();
        await _context.SaveChangesAsync();
        return Json(new { success = true });
    }

    [HttpPost]
    public async Task<IActionResult> UpdateOrder([FromBody] UpdateOrderRequest request)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var entries = await _context.PlaylistSongs
            .Where(ps => ps.PlaylistId == request.PlaylistId && ps.Playlist.UserId == userId)
            .OrderBy(ps => ps.Id)
            .ToListAsync();

        // The client must send exactly the songs the playlist holds, or a stale page could lose some.
        if (entries.Count == 0 ||
            !entries.Select(e => e.SongId).OrderBy(x => x).SequenceEqual(request.SongIds.OrderBy(x => x)))
        {
            return Json(new { success = false, message = "The playlist changed. Reload and try again." });
        }

        // Entries are ordered by Id, which cannot be changed, so the songs are reassigned instead.
        for (var i = 0; i < entries.Count; i++)
        {
            entries[i].SongId = request.SongIds[i];
        }

        await _context.SaveChangesAsync();
        return Json(new { success = true });
    }

    [HttpPost]
    public async Task<IActionResult> Delete([FromBody] int id)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlist = await _context.Playlists
            .Include(p => p.PlaylistSongs)
            .FirstOrDefaultAsync(p => p.Id == id && p.UserId == userId);

        if (playlist == null)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = false, message = "Playlist not found" });
            }
            return NotFound();
        }

        // Remove all playlist songs first (cascade delete will handle this, but being explicit)
        _context.PlaylistSongs.RemoveRange(playlist.PlaylistSongs);
        _context.Playlists.Remove(playlist);
        await _context.SaveChangesAsync();

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = true, message = "Playlist deleted successfully" });
        }

        return RedirectToAction("Index");
    }

    [HttpPost]
    public async Task<IActionResult> RemoveSong([FromBody] RemoveSongRequest request)
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        var playlist = await _context.Playlists.FindAsync(request.PlaylistId);

        if (playlist == null || playlist.UserId != userId)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = false, message = "Playlist not found" });
            }
            return NotFound();
        }

        var playlistSong = await _context.PlaylistSongs
            .FirstOrDefaultAsync(ps => ps.PlaylistId == request.PlaylistId && ps.SongId == request.SongId);

        if (playlistSong == null)
        {
            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = false, message = "Song not found in playlist" });
            }
            return NotFound();
        }

        _context.PlaylistSongs.Remove(playlistSong);
        await _context.SaveChangesAsync();

        if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
        {
            return Json(new { success = true, message = "Song removed from playlist" });
        }

        return RedirectToAction("Details", new { id = request.PlaylistId });
    }

    public class UpdateOrderRequest
    {
        public int PlaylistId { get; set; }
        public List<int> SongIds { get; set; } = new();
    }

    public class RemoveSongRequest
    {
        public int PlaylistId { get; set; }
        public int SongId { get; set; }
    }
}