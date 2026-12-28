using Microsoft.EntityFrameworkCore;
using SpotifyClone.Data;
using SpotifyClone.Models;

namespace SpotifyClone.Services;

/// <summary>Library queries shared by several pages.</summary>
public static class LibraryQueries
{
    public static IQueryable<Song> SongsMatching(this ApplicationDbContext db, string userId, string? search)
    {
        var query = db.Songs.Where(s => s.UserId == userId);
        if (string.IsNullOrWhiteSpace(search)) return query;

        var text = search.Trim().ToLower();
        return query.Where(s =>
            s.Title.ToLower().Contains(text) ||
            (s.Artist != null && s.Artist.ToLower().Contains(text)) ||
            (s.Album != null && s.Album.ToLower().Contains(text)));
    }

    public static IQueryable<Video> VideosMatching(this ApplicationDbContext db, string userId, string? search)
    {
        var query = db.Videos.Where(v => v.UserId == userId);
        if (string.IsNullOrWhiteSpace(search)) return query;

        var text = search.Trim().ToLower();
        return query.Where(v => v.Title.ToLower().Contains(text));
    }

    /// <summary>Distinct songs, most recently played first.</summary>
    public static IQueryable<Song> RecentlyPlayed(this ApplicationDbContext db, string userId, int count)
    {
        var lastPlays = db.PlayedHistories
            .Where(h => h.UserId == userId)
            .GroupBy(h => h.SongId)
            .Select(g => new { SongId = g.Key, Last = g.Max(h => h.PlayedAt) });

        return lastPlays
            .Join(db.Songs, p => p.SongId, s => s.Id, (p, s) => new { p.Last, Song = s })
            .OrderByDescending(x => x.Last)
            .Take(count)
            .Select(x => x.Song);
    }

    public static IQueryable<Playlist> PlaylistsWithSongs(this ApplicationDbContext db, string userId) =>
        db.Playlists
            .Where(p => p.UserId == userId)
            .Include(p => p.PlaylistSongs)
            .ThenInclude(ps => ps.Song)
            .AsSplitQuery()
            .AsNoTracking();
}
