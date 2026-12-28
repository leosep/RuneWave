using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RuneWave.Models;
using SpotifyClone.Data;
using SpotifyClone.Models;
using SpotifyClone.Services;

namespace RuneWave.Controllers;

public class HomeController : Controller
{
    private readonly ApplicationDbContext _context;

    public HomeController(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<IActionResult> Index()
    {
        var hour = DateTime.Now.Hour;
        var model = new HomeViewModel
        {
            Greeting = hour < 12 ? "Good morning" : hour < 19 ? "Good afternoon" : "Good evening",
            Stations = (await StationCatalog.LoadAsync()).Take(12).ToList()
        };

        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId != null)
        {
            model.RecentlyPlayed = await _context.RecentlyPlayed(userId, 12).AsNoTracking().ToListAsync();
            model.RecentlyAdded = await _context.Songs.AsNoTracking()
                .Where(s => s.UserId == userId)
                .OrderByDescending(s => s.UploadedAt).ThenByDescending(s => s.Id)
                .Take(12).ToListAsync();
            model.Playlists = await _context.PlaylistsWithSongs(userId)
                .OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id).Take(12).ToListAsync();
            model.LikedCount = await _context.Favorites.CountAsync(f => f.UserId == userId);
        }

        return View(model);
    }

    public async Task<IActionResult> Search(string? q)
    {
        var stations = await StationCatalog.LoadAsync();
        var model = new SearchViewModel
        {
            Query = q?.Trim() ?? "",
            Genres = stations.Where(s => s.Category != null).Select(s => s.Category!).Distinct().OrderBy(c => c).ToList()
        };

        if (model.Query.Length > 0)
        {
            model.Stations = StationCatalog.Search(stations, model.Query).Take(12).ToList();

            var userId = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (userId != null)
            {
                var text = model.Query.ToLower();
                model.Songs = await _context.SongsMatching(userId, model.Query).AsNoTracking()
                    .OrderByDescending(s => s.Title.ToLower().StartsWith(text)).ThenBy(s => s.Title)
                    .Take(20).ToListAsync();
                model.Videos = await _context.VideosMatching(userId, model.Query).AsNoTracking()
                    .OrderBy(v => v.Title).ThenBy(v => v.Id).Take(12).ToListAsync();
                model.Playlists = await _context.PlaylistsWithSongs(userId)
                    .Where(p => p.Name.ToLower().Contains(text))
                    .OrderBy(p => p.Name).ThenBy(p => p.Id).Take(12).ToListAsync();
            }
        }

        return View(model);
    }

    [AllowAnonymous]
    public IActionResult Privacy()
    {
        return View();
    }

    [AllowAnonymous]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        return View(new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
    }
}
