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

    private readonly ApplicationDbContext _context;
    private readonly VideoScannerService _scannerService;

    public VideosController(ApplicationDbContext context, VideoScannerService scannerService)
    {
        _context = context;
        _scannerService = scannerService;
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    public async Task<IActionResult> Index(string search = "", string sort = "title", int page = 1)
    {
        page = Math.Clamp(page, 1, 100_000);
        var query = _context.VideosMatching(UserId, search).AsNoTracking();
        var total = await query.CountAsync();
        var sorted = sort == "recent"
            ? query.OrderByDescending(v => v.AddedAt).ThenByDescending(v => v.Id)
            : query.OrderBy(v => v.Title).ThenBy(v => v.Id);

        ViewBag.Search = search;
        ViewBag.Sort = sort;
        ViewBag.CurrentPage = page;
        ViewBag.Total = total;
        ViewBag.HasMore = page * PageSize < total;

        return View(await sorted.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync());
    }

    public async Task<IActionResult> Play(int id)
    {
        var video = await FindAsync(id);
        return video == null ? NotFound() : View(video);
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

    private Task<Video?> FindAsync(int id) =>
        _context.Videos.AsNoTracking().FirstOrDefaultAsync(v => v.Id == id && v.UserId == UserId);
}
