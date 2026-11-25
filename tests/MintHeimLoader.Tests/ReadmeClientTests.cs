using System.Net;
using System.Text;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Tests;

public class ReadmeClientTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.RequestUri!.PathAndQuery);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static ThunderstoreClient Client(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://example.test") },
            System.IO.Path.GetTempPath());

    [Fact]
    public async Task FetchesReadmeFromTheExperimentalEndpointAndCachesIt()
    {
        var handler = new StubHandler(_ => Json("""{"markdown":"# Hi","is_edited":false}"""));
        var client = Client(handler);
        var version = PackageVersion.Parse("1.2.3");

        var first = await client.GetReadmeAsync("Owner", "Mod", version);
        var second = await client.GetReadmeAsync("owner", "mod", version);

        Assert.Equal("# Hi", first);
        Assert.Equal("# Hi", second);
        Assert.Equal(["/api/experimental/package/Owner/Mod/1.2.3/readme/"], handler.Requests);
    }

    [Fact]
    public async Task MissingReadmeIsNullAndAlsoCached()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var client = Client(handler);
        var version = PackageVersion.Parse("1.0.0");

        Assert.Null(await client.GetReadmeAsync("A", "B", version));
        Assert.Null(await client.GetReadmeAsync("A", "B", version));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ServerErrorsAreNotCachedAndSurface()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var client = Client(handler);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.GetReadmeAsync("A", "B", PackageVersion.Parse("1.0.0")));
    }
}
