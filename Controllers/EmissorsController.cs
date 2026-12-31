using Microsoft.AspNetCore.Mvc;
using SpotifyClone.Models;
using SpotifyClone.Services;

namespace SpotifyClone.Controllers;

public class EmissorsController : Controller
{
    // Types that are not sound: the station's web page, an error message, or a playlist (HLS, M3U, PLS).
    private static readonly string[] NotAudio = ["text/", "html", "xml", "json", "mpegurl", "scpls"];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<EmissorsController> _logger;

    public EmissorsController(IHttpClientFactory httpClientFactory, ILogger<EmissorsController> logger)
    {
        _logger = logger;
        _httpClientFactory = httpClientFactory;
    }

    public async Task<IActionResult> Index(string country = "", string category = "", string search = "")
    {
        var emissors = await StationCatalog.LoadAsync();

        var query = emissors.AsEnumerable();

        if (!string.IsNullOrEmpty(country))
        {
            query = query.Where(e => e.Country.Equals(country, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(category))
        {
            query = query.Where(e => e.Category != null && e.Category.Equals(category, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrEmpty(search))
        {
            query = StationCatalog.Search(query, search.Trim());
        }

        var countries = emissors.Select(e => e.Country).Distinct().OrderBy(c => c).ToList();
        var categories = emissors.Where(e => e.Category != null).Select(e => e.Category!).Distinct().OrderBy(c => c).ToList();

        ViewBag.Countries = countries;
        ViewBag.Categories = categories;
        ViewBag.SelectedCountry = country;
        ViewBag.SelectedCategory = category;
        ViewBag.Search = search;

        return View(query.ToList());
    }

    [HttpGet]
    public async Task Stream(int id)
    {
        var emissors = await StationCatalog.LoadAsync();
        var emissor = emissors.FirstOrDefault(e => e.Id == id);
        if (emissor == null || string.IsNullOrEmpty(emissor.StreamUrl))
        {
            HttpContext.Response.StatusCode = 404;
            await HttpContext.Response.WriteAsync("Station not found");
            return;
        }

        var client = _httpClientFactory.CreateClient();
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Get, emissor.StreamUrl);
            request.Headers.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
            request.Headers.Add("Accept", "*/*");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            response.EnsureSuccessStatusCode();

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (NotAudio.Any(t => contentType.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                // Failing here tells the listener at once, instead of leaving the browser with something it can't play.
                throw new InvalidDataException($"The address returned {contentType} instead of audio.");
            }
            // A station must not be able to serve a web page from this site's address.
            if (!contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
                !contentType.Equals("application/ogg", StringComparison.OrdinalIgnoreCase))
            {
                contentType = "audio/mpeg";
            }
            HttpContext.Response.StatusCode = 200;
            HttpContext.Response.ContentType = contentType;
            HttpContext.Response.Headers["Cache-Control"] = "no-store";

            var buffering = HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>();
            buffering?.DisableBuffering();

            // Without the token, the download would go on forever after the listener leaves.
            using var remoteStream = await response.Content.ReadAsStreamAsync(HttpContext.RequestAborted);
            await remoteStream.CopyToAsync(HttpContext.Response.Body, HttpContext.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            if (!HttpContext.Response.HasStarted && !HttpContext.RequestAborted.IsCancellationRequested)
            {
                _logger.LogWarning("Station {Id} ({Name}) did not answer in time", emissor.Id, emissor.Name);
                HttpContext.Response.StatusCode = 504;
                await HttpContext.Response.WriteAsync("The radio station did not respond in time.");
            }
        }
        catch (Exception e)
        {
            if (!HttpContext.Response.HasStarted)
            {
                _logger.LogWarning("Station {Id} ({Name}) is not available: {Reason}", emissor.Id, emissor.Name, e.Message);
                HttpContext.Response.StatusCode = 502;
                await HttpContext.Response.WriteAsync("Unable to reach the radio station stream.");
            }
        }
    }
}
