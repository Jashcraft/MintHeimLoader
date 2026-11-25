using System.IO.Compression;
using System.Net;
using System.Text;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Tests;

public class CatalogDownloadTests
{
    private const string Packages = """
        [ { "name": "Jotunn", "owner": "ValheimModding", "versions": [
            { "version_number": "2.30.2", "dependencies": [], "download_url": "https://x/1", "file_size": 1 } ] } ]
        """;

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static byte[] Gzip(string text)
    {
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
            zip.Write(Encoding.UTF8.GetBytes(text));
        return buffer.ToArray();
    }

    private static HttpResponseMessage GzipResponse(string text, DateTimeOffset modified)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Gzip(text)) };
        response.Content.Headers.ContentEncoding.Add("gzip");
        response.Content.Headers.LastModified = modified;
        return response;
    }

    private static ThunderstoreClient Client(StubHandler handler, string cache) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://example.test") }, cache);

    [Fact]
    public async Task AsksForGzipAndReadsTheCompressedResponse()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => GzipResponse(Packages, DateTimeOffset.UtcNow));
        var reported = new List<double>();

        var catalog = await Client(handler, dir.Path).LoadCatalogAsync(new Progress<double>(reported.Add));

        Assert.Contains(handler.Requests[0].Headers.AcceptEncoding, e => e.Value == "gzip");
        Assert.Equal("ValheimModding-Jotunn", Assert.Single(catalog.Packages).FullName);
        Assert.Equal(Packages, File.ReadAllText(System.IO.Path.Combine(dir.Path, "valheim-packages.json")));
    }

    [Fact]
    public async Task ReportsProgressAgainstTheCompressedSize()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => GzipResponse(Packages, DateTimeOffset.UtcNow));
        var progress = new SynchronousProgress();

        await Client(handler, dir.Path).LoadCatalogAsync(progress);

        Assert.NotEmpty(progress.Values);
        Assert.All(progress.Values, v => Assert.InRange(v, 0.0, 1.0));
        Assert.Equal(1.0, progress.Values[^1]);
    }

    private sealed class SynchronousProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }

    [Fact]
    public async Task StillReadsAnUncompressedResponse()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Packages) });

        var client = Client(handler, dir.Path);
        Assert.Single((await client.LoadCatalogAsync()).Packages);
        Assert.Equal(CatalogSource.Downloaded, client.LastSource);
    }

    [Fact]
    public async Task SecondLoadSendsTheSavedTimestampAndSkipsTheDownloadOnNotModified()
    {
        using var dir = new TempDir();
        var modified = new DateTimeOffset(2026, 11, 25, 0, 31, 28, TimeSpan.Zero);
        var handler = new StubHandler(r => r.Headers.IfModifiedSince is not null
            ? new HttpResponseMessage(HttpStatusCode.NotModified)
            : GzipResponse(Packages, modified));
        var client = Client(handler, dir.Path);

        await client.LoadCatalogAsync();
        Assert.Equal(CatalogSource.Downloaded, client.LastSource);

        var again = await client.LoadCatalogAsync();

        Assert.Equal(CatalogSource.Unchanged, client.LastSource);
        Assert.Equal(modified, handler.Requests[1].Headers.IfModifiedSince);
        Assert.Single(again.Packages);
    }

    [Fact]
    public async Task UsesTheSavedCopyWhenThunderstoreCannotBeReached()
    {
        using var dir = new TempDir();
        var online = true;
        var handler = new StubHandler(_ => online
            ? GzipResponse(Packages, DateTimeOffset.UtcNow)
            : throw new HttpRequestException("no network"));
        var client = Client(handler, dir.Path);
        await client.LoadCatalogAsync();

        online = false;
        var catalog = await client.LoadCatalogAsync();

        Assert.Equal(CatalogSource.SavedCopy, client.LastSource);
        Assert.Single(catalog.Packages);
    }

    [Fact]
    public async Task OfflineWithNothingSavedIsAnError()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => throw new HttpRequestException("no network"));

        await Assert.ThrowsAsync<HttpRequestException>(() => Client(handler, dir.Path).LoadCatalogAsync());
    }

    [Fact]
    public async Task ABrokenDownloadNeverReplacesAGoodSavedCopyAndFallsBackToIt()
    {
        using var dir = new TempDir();
        var firstTime = true;
        var handler = new StubHandler(_ =>
        {
            if (firstTime) { firstTime = false; return GzipResponse(Packages, DateTimeOffset.UtcNow); }
            var bad = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3, 4]) };
            bad.Content.Headers.ContentEncoding.Add("gzip");
            return bad;
        });
        var client = Client(handler, dir.Path);
        await client.LoadCatalogAsync();

        var catalog = await client.LoadCatalogAsync();

        Assert.Equal(CatalogSource.SavedCopy, client.LastSource);
        Assert.Single(catalog.Packages);
        Assert.Equal(Packages, File.ReadAllText(System.IO.Path.Combine(dir.Path, "valheim-packages.json")));
    }
}
