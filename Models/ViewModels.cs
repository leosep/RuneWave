namespace SpotifyClone.Models;

public class HomeViewModel
{
    public string Greeting { get; set; } = "";
    public List<Song> RecentlyPlayed { get; set; } = new();
    public List<Song> RecentlyAdded { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
    public List<Emissor> Stations { get; set; } = new();
    public int LikedCount { get; set; }
}

public class SearchViewModel
{
    public string Query { get; set; } = "";
    public List<Song> Songs { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
    public List<Emissor> Stations { get; set; } = new();
    public List<Video> Videos { get; set; } = new();
    public List<string> Genres { get; set; } = new();
    public bool IsEmpty => Songs.Count == 0 && Playlists.Count == 0 && Stations.Count == 0 && Videos.Count == 0;
}

/// <summary>A list of songs. <see cref="Context"/> identifies it so the player knows what is playing.</summary>
public class TrackListModel
{
    public IEnumerable<Song> Songs { get; set; } = Enumerable.Empty<Song>();
    public string Context { get; set; } = "";
    public int? PlaylistId { get; set; }
    /// <summary>Endpoint returning every song of the list, when the page only shows part of it.</summary>
    public string? Source { get; set; }
}

public record VideoSubtitle(string Id, string Label, string Language);

/// <summary>What the player needs to know to play a video.</summary>
public class VideoInfo
{
    public int Position { get; set; }
    public List<VideoSubtitle> Subtitles { get; set; } = new();
    /// <summary>Names of the audio tracks, in the order of the file.</summary>
    public List<string> Audio { get; set; } = new();
    /// <summary>Why the file cannot be played as it is, or null: "format" or the name of the audio codec.</summary>
    public string? Problem { get; set; }
    /// <summary>"yes", "no", or the codec string to ask the browser about.</summary>
    public string Picture { get; set; } = "yes";
    public bool CanConvert { get; set; }
}

public record CoverModel(string? Url, string? Seed, string Icon = "note");

public static class Ui
{
    public static bool HasArt(string? url) =>
        !string.IsNullOrWhiteSpace(url) && !url.Contains("via.placeholder.com");

    /// <summary>Stable colour per name. Must match hue() in wwwroot/js/player.js.</summary>
    public static int Hue(string? text)
    {
        var hue = 7;
        foreach (var c in text ?? "") hue = (hue * 31 + c) % 360;
        return hue;
    }

    public static string Duration(int seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : t.ToString("m\\:ss");
    }

    public static string Count(int n, string noun) => $"{n:N0} {noun}{(n == 1 ? "" : "s")}";
}
