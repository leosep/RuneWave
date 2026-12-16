using System.Text.Json;
using SpotifyClone.Models;

namespace SpotifyClone.Services;

public static class StationCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static async Task<List<Emissor>> LoadAsync()
    {
        var filePath = Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "data", "emissors.json");
        var json = await System.IO.File.ReadAllTextAsync(filePath);
        return JsonSerializer.Deserialize<List<Emissor>>(json, JsonOptions) ?? new List<Emissor>();
    }

    public static IEnumerable<Emissor> Search(IEnumerable<Emissor> stations, string text) =>
        stations.Where(e =>
            e.Name.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            e.Country.Contains(text, StringComparison.OrdinalIgnoreCase) ||
            (e.Category?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));
}
