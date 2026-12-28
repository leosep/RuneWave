using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SpotifyClone.Services;

public record SubtitleFile(string Path, string Label, string Language);

/// <summary>Finds the subtitles and the poster that sit next to a video, and reads subtitles in the format browsers use.</summary>
public static partial class VideoFiles
{
    private const long MaxSubtitleBytes = 10 * 1024 * 1024;
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp"];

    /// <summary>Movie.srt, Movie.es.srt, Movie.en.forced.vtt... for Movie.mp4.</summary>
    public static List<SubtitleFile> Subtitles(string videoPath)
    {
        var name = Path.GetFileNameWithoutExtension(videoPath);
        return Siblings(videoPath)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".srt" or ".vtt")
            .Select(f => (File: f, Name: Path.GetFileNameWithoutExtension(f)))
            .Where(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                        f.Name.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.File, StringComparer.OrdinalIgnoreCase)
            .Select(f =>
            {
                var parts = f.Name[name.Length..].Split('.', 2, StringSplitOptions.RemoveEmptyEntries);
                var (label, language) = DescribeLanguage(parts.FirstOrDefault());
                return new SubtitleFile(f.File, parts.Length > 1 ? $"{label} ({parts[1]})" : label, language);
            })
            .ToList();
    }

    /// <summary>Movie.jpg or Movie-poster.jpg; or poster.jpg / folder.jpg when the movie has a folder of its own.</summary>
    public static string? Poster(string videoPath)
    {
        var name = Path.GetFileNameWithoutExtension(videoPath);
        var siblings = Siblings(videoPath);
        var names = new List<string> { name, name + "-poster" };
        if (siblings.Count(f => VideoScannerService.IsVideo(f)) == 1) names.AddRange(["poster", "folder"]);

        var images = siblings.Where(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())).ToList();
        return names
            .Select(n => images.FirstOrDefault(i => Path.GetFileNameWithoutExtension(i).Equals(n, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(i => i != null);
    }

    private static string[] Siblings(string videoPath)
    {
        var folder = Path.GetDirectoryName(videoPath);
        try
        {
            return folder != null && Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>A subtitle file as WebVTT, or null if it cannot be read.</summary>
    public static async Task<string?> ReadAsVttAsync(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxSubtitleBytes) return null;
            var text = Decode(await File.ReadAllBytesAsync(path)).Replace("\r\n", "\n").Replace('\r', '\n');
            if (text.StartsWith("WEBVTT")) return text;

            // SRT is almost the same: the times use a comma, and some files carry {\an8} style marks.
            text = SrtTime().Replace(text, m => $"{m.Groups[1].Value.PadLeft(2, '0')}:{m.Groups[2]}.{m.Groups[3].Value.PadRight(3, '0')}");
            return "WEBVTT\n\n" + StyleMark().Replace(text, "").TrimStart();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(?<!\d)(\d{1,2}):(\d{2}:\d{2})[,.](\d{1,3})(?=\s*-->|[ \t]*(?:\n|$|[A-Z]\d))")]
    private static partial Regex SrtTime();

    [GeneratedRegex(@"\{\\[^}\n]*\}")]
    private static partial Regex StyleMark();

    // Subtitles found online are often in the old Windows encoding, which would show accents as garbage.
    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        try
        {
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            return CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(bytes);
        }
    }

    // Movie files use codes that .NET does not know for some languages.
    private static readonly Dictionary<string, string> OldCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fre"] = "fr", ["ger"] = "de", ["dut"] = "nl", ["chi"] = "zh", ["gre"] = "el", ["cze"] = "cs", ["rum"] = "ro", ["per"] = "fa"
    };
    private static readonly CultureInfo[] Languages = CultureInfo.GetCultures(CultureTypes.NeutralCultures);

    /// <summary>"es", "spa", "es-MX" or "Spanish" as a name to show and a language code. Anything else is shown as it is.</summary>
    public static (string Label, string Language) DescribeLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Equals("und", StringComparison.OrdinalIgnoreCase)) return ("Subtitles", "");
        var main = code.Split('-', '_')[0];
        if (OldCodes.TryGetValue(main, out var known)) main = known;
        var culture = Languages.FirstOrDefault(c => c.Name.Length > 0 && (
            c.TwoLetterISOLanguageName.Equals(main, StringComparison.OrdinalIgnoreCase) ||
            c.ThreeLetterISOLanguageName.Equals(main, StringComparison.OrdinalIgnoreCase) ||
            c.EnglishName.Equals(main, StringComparison.OrdinalIgnoreCase)));
        if (culture == null) return (code, "");
        var region = code.Length > main.Length && code.Contains('-') ? $" ({code[(code.IndexOf('-') + 1)..].ToUpperInvariant()})" : "";
        return (culture.EnglishName + region, culture.TwoLetterISOLanguageName);
    }
}
