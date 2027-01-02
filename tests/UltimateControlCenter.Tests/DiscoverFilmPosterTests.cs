using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using UltimateControlCenter.Services;
using Xunit;

namespace UltimateControlCenter.Tests;

public sealed class DiscoverFilmPosterTests
{
    private const string Image = "https://m.media-amazon.com/images/M/example.jpg";

    private static JsonObject Row(string id, string title, int year, string kind = "movie", string image = Image) =>
        new() { ["id"] = id, ["l"] = title, ["y"] = year, ["qid"] = kind, ["i"] = new JsonObject { ["imageUrl"] = image } };

    private static JsonObject Data(params JsonObject[] items) => new() { ["d"] = new JsonArray(items) };

    [Theory]
    [InlineData("tt2224026")]
    [InlineData("2224026")]
    [InlineData(" TT2224026 ")]
    public void UsesCanonicalIdEvenForTranslatedTitles(string id)
    {
        var film = new DiscoverFilmPoster(id, "Local title", 2015);
        Assert.Equal("tt2224026", film.Query());
        Assert.Empty(film.SelectImage(Data(Row("tt3333333", "Local title", 2015))));
        Assert.Equal(Image, film.SelectImage(Data(Row("tt2224026", "Home", 2015))));
    }

    [Fact]
    public void MissingIdRequiresOneMovieWithTheExactTitleAndYear()
    {
        var film = new DiscoverFilmPoster(null, "Spider-Man", 2002);
        Assert.Equal("Spider Man 2002", film.Query());
        var wrong = Data(Row("tt1111111", "Spider Man Returns", 2002),
            Row("tt2222222", "Spider Man", 2001), Row("tt3333333", "Spider Man", 2002, "tvSeries"));
        Assert.Empty(film.SelectImage(wrong));
        var matches = wrong["d"]!.AsArray();
        matches.Add(Row("tt0145487", "SPIDER-MAN", 2002));
        Assert.Equal(Image, film.SelectImage(wrong));
        matches.Add(Row("tt4444444", "Spider Man", 2002, image: ""));
        Assert.Empty(film.SelectImage(wrong));
    }

    [Theory]
    [InlineData("1917.2019.1080p", "1917", 2019)]
    [InlineData("Blade.Runner.2049.2017", "Blade Runner 2049", 2017)]
    [InlineData("Alien.1979.REMASTERED.2020.1080p", "Alien", 1979)]
    [InlineData("Alien.1979.2020.Remastered.1080p", "Alien", 1979)]
    [InlineData("Alien (1979) (2020 Remastered) 1080p", "Alien", 1979)]
    [InlineData("Alien [1979] - [2020 Restoration] 1080p", "Alien", 1979)]
    [InlineData("Alien 1979\u00a02020 Remastered 1080p", "Alien", 1979)]
    [InlineData("Alien (1979)\u202f[2020 Restoration]", "Alien", 1979)]
    [InlineData("Blade Runner 2049 (2017) [2020 Remastered]", "Blade Runner 2049", 2017)]
    [InlineData("Blade.Runner.2049.2017.Remastered.1080p", "Blade Runner 2049", 2017)]
    [InlineData("2001_A_Space_Odyssey_1968_4K_Restoration_2018", "2001 A Space Odyssey", 1968)]
    [InlineData("Blade.Runner.2049.2017.BluRay.2021", "Blade Runner 2049", 2017)]
    [InlineData("Remastered.2019.720p", "Remastered", 2019)]
    [InlineData("2001_A_Space_Odyssey_1968", "2001 A Space Odyssey", 1968)]
    [InlineData("Home (2015)", "Home", 2015)]
    [InlineData("1917", "1917", 0)]
    public void SeparatesYearFromNumericTitles(string name, string title, int year)
    {
        Assert.Equal((title, year), TasteDiscoveryAndSpaceService.FallbackFilmTitle(name));
    }

    // Three waves of four successful requests take longer than the six-second
    // timeout, but every individual HTTP request fits comfortably within it.
    private sealed class SlowPosterHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(2250), ct);
            string id = Path.GetFileNameWithoutExtension(request.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Data(Row(id, "Example", 2015)).ToJsonString())
            };
        }
    }

    [Fact]
    public async Task QueuedPostersEachGetTheirOwnHttpTimeout()
    {
        using var client = new HttpClient(new SlowPosterHandler());
        var requests = Enumerable.Range(1, 12).Select(i => TasteDiscoveryAndSpaceService.DiscoverFilmPosterAsync(
            new DiscoverFilmPoster($"tt9876543{i:D2}", "Example", 2015), CancellationToken.None, client));
        Assert.All(await Task.WhenAll(requests), image => Assert.Equal(Image, image));
    }

    [Fact]
    public void RejectsInsufficientEvidenceAndInvalidImages()
    {
        Assert.Empty(DiscoverFilmPoster.NormalizeImdbId("0"));
        Assert.Empty(DiscoverFilmPoster.NormalizeImdbId("tt0000000"));
        Assert.Empty(new DiscoverFilmPoster(null, "Home", 0).Query());
        Assert.Empty(new DiscoverFilmPoster(null, "", 2015).Query());
        Assert.Equal("1917", new DiscoverFilmPoster(null, "1917", 2019).Query());
        var film = new DiscoverFilmPoster("tt2224026", "Home", 2015);
        Assert.Empty(film.SelectImage(new JsonObject()));
        Assert.Empty(film.SelectImage(Data(new JsonObject())));
        foreach (var url in new[] { "", "not a URL", "http://m.media-amazon.com/a.jpg", "https://m.media-amazon.com.example.org/a.jpg" })
            Assert.Empty(film.SelectImage(Data(Row("tt2224026", "Home", 2015, image: url))));
    }
}
