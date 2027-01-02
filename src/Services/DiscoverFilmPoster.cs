using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;

namespace UltimateControlCenter.Services;

internal sealed record DiscoverFilmPoster(string? ImdbId, string? Title, int Year)
{
    internal static string NormalizeImdbId(string? value)
    {
        string digits = (value ?? "").Trim();
        if (digits.StartsWith("tt", StringComparison.OrdinalIgnoreCase)) digits = digits[2..];
        return digits.Length is >= 6 and <= 10 && digits.All(char.IsAsciiDigit) && digits.Any(c => c != '0')
            ? "tt" + digits : "";
    }

    private static string Words(string? value) =>
        Regex.Replace((value ?? "").Normalize(NormalizationForm.FormKC), @"[^\p{L}\p{M}\p{N}]+", " ").Trim();

    internal string Query()
    {
        string id = NormalizeImdbId(ImdbId);
        if (id.Length > 0) return id;
        if (Year is < 1888 or > 2099 || Title is not { Length: > 0 and <= 180 }) return "";
        string title = Words(Title);
        if (title.Length == 0) return "";
        return title.All(char.IsAsciiDigit) ? title : $"{title} {Year}";
    }

    // Never use the first suggestion as a default. Even a single year can contain
    // several films with the same title, or a TV show with a matching name.
    internal string SelectImage(JsonNode? response) => Match(response).Image;
    internal (string Id, string Image) Match(JsonNode? response)
    {
        if (response is not JsonObject root || root["d"] is not JsonArray suggestions) return ("", "");
        string id = NormalizeImdbId(ImdbId);
        string title = id == "" ? Words(Title) : "";
        string found = "", image = "";
        foreach (var row in suggestions.OfType<JsonObject>())
        {
            if (row["qid"]?.ToString() is not ("movie" or "tvMovie" or "short" or "video")) continue;
            string candidate = NormalizeImdbId(row["id"]?.ToString());
            if (candidate == "") continue;
            if (id.Length > 0)
            {
                if (candidate != id) continue;
            }
            else if (title.Length == 0 || !int.TryParse(row["y"]?.ToString(), out int year) || year != Year ||
                     !title.Equals(Words(row["l"]?.ToString()), StringComparison.OrdinalIgnoreCase)) continue;
            if (found.Length > 0 && found != candidate) return ("", "");
            found = candidate;
            if (row["i"] is JsonObject art && Uri.TryCreate(art["imageUrl"]?.ToString(), UriKind.Absolute, out var url)
                && url.Scheme == "https" && url.IsDefaultPort && url.UserInfo == "" && url.Host == "m.media-amazon.com")
                image = url.AbsoluteUri;
        }
        return (found, image);
    }
}

public sealed partial class TasteDiscoveryAndSpaceService
{
    private static readonly MemoryCache PosterCache = new(new MemoryCacheOptions { SizeLimit = 512 });
    private static readonly SemaphoreSlim PosterRequests = new(4, 4);

    internal static async Task<string> DiscoverFilmPosterAsync(DiscoverFilmPoster film, CancellationToken ct, HttpClient? client = null)
    {
        string query = film.Query();
        if (query == "") return "";
        var key = (query, film.Year, DiscoverFilmPoster.NormalizeImdbId(film.ImdbId));
        if (PosterCache.TryGetValue(key, out string? cached)) return cached ?? "";

        try
        {
            await PosterRequests.WaitAsync(ct);
            try
            {
                if (PosterCache.TryGetValue(key, out cached)) return cached ?? "";
                char bucket = char.IsAsciiLetterOrDigit(query[0]) ? char.ToLowerInvariant(query[0]) : 'x';
                string url = $"https://v3.sg.media-imdb.com/suggestion/{bucket}/{Uri.EscapeDataString(query)}.json";
                // Queue time belongs to earlier requests. Give this lookup its own HTTP budget.
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                string json = await (client ?? Http).GetStringAsync(url, timeout.Token);
                string image = film.SelectImage(JsonNode.Parse(json));
                return PosterCache.Set(key, image, new MemoryCacheEntryOptions().SetSize(1)
                    .SetAbsoluteExpiration(image == "" ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(6)));
            }
            finally { PosterRequests.Release(); }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return "";
        }
    }
}
