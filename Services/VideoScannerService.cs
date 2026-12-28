using Microsoft.EntityFrameworkCore;
using SpotifyClone.Data;
using SpotifyClone.Models;

namespace SpotifyClone.Services;

public class VideoScannerService
{
    /// <summary>
    /// Formats that browsers can play, and the type each is served with. MOV is the same container as MP4, and browsers
    /// accept it only under that name. Whether an MKV plays depends on the browser and on the codecs inside.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"] = "video/mp4",
        [".m4v"] = "video/mp4",
        [".mov"] = "video/mp4",
        [".webm"] = "video/webm",
        [".ogv"] = "video/ogg",
        [".mkv"] = "video/x-matroska"
    };

    private static readonly SemaphoreSlim ScanLock = new(1, 1);

    private readonly ApplicationDbContext _context;
    private readonly IConfiguration _configuration;

    public VideoScannerService(ApplicationDbContext context, IConfiguration configuration)
    {
        _context = context;
        _configuration = configuration;
    }

    /// <summary>
    /// Imports new videos, one scan at a time so that none is added twice. As with songs, a file belongs to whoever
    /// scans it first. Returns how many were added, or null if the video folder is not available.
    /// </summary>
    public async Task<int?> ScanAndImportVideosAsync(string userId)
    {
        var folder = _configuration["VideoFolder"];
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        await ScanLock.WaitAsync();
        try
        {
            var known = (await _context.Videos.Select(v => v.FilePath).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            var added = 0;
            foreach (var path in Directory.EnumerateFiles(folder, "*", options))
            {
                if (!ContentTypes.ContainsKey(Path.GetExtension(path)) || known.Contains(path)) continue;

                // The file name is used because titles inside video files are often missing or wrong.
                _context.Videos.Add(new Video
                {
                    Title = Path.GetFileNameWithoutExtension(path),
                    FilePath = path,
                    UserId = userId,
                    DurationSeconds = ReadDuration(path)
                });
                added++;
            }
            await _context.SaveChangesAsync();
            return added;
        }
        finally
        {
            ScanLock.Release();
        }
    }

    private static int? ReadDuration(string path)
    {
        try
        {
            using var file = TagLib.File.Create(path);
            var seconds = (int)file.Properties.Duration.TotalSeconds;
            return seconds > 0 ? seconds : null;
        }
        catch
        {
            return null; // Unknown or damaged metadata: the browser may still play it
        }
    }
}
