using System.Net;
using System.Text;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Tests;

public class HexiumCatalogTests
{
    private static ModVersion Version(string number, string url = "https://x/z") =>
        new(PackageVersion.Parse(number), url, [], 1);

    private static ModPackage Package(
        ModSource source, bool deprecated = false, string name = "Mod", params string[] versions) =>
        new("Owner", name, source + " description", null, 0, deprecated, [],
            versions.Select(v => Version(v, $"https://{source}/{v}")).ToList(), Source: source);

    [Fact]
    public void AModOnOneSiteKeepsThatSite()
    {
        var catalog = new Catalog([Package(ModSource.Hexium, versions: "1.0.0")]);

        Assert.Equal(ModSource.Hexium, catalog.Find("Owner-Mod")!.Source);
    }

    [Fact]
    public void ThunderstoreWinsATieBetweenIdenticalListings()
    {
        var catalog = new Catalog([
            Package(ModSource.Hexium, versions: "1.0.0"),
            Package(ModSource.Thunderstore, versions: "1.0.0")]);

        var mod = catalog.Find("Owner-Mod")!;

        Assert.Equal(ModSource.Thunderstore, mod.Source);
        Assert.Single(mod.Versions);
    }

    [Fact]
    public void ASiteWithANewerReleaseWinsSoAModThatMovedIsNotStuckOnItsOldCopy()
    {
        var catalog = new Catalog([
            Package(ModSource.Thunderstore, versions: "1.0.0"),
            Package(ModSource.Hexium, versions: ["1.0.0", "1.1.0"])]);

        var mod = catalog.Find("Owner-Mod")!;

        Assert.Equal(ModSource.Hexium, mod.Source);
        Assert.Equal(PackageVersion.Parse("1.1.0"), mod.Latest.Version);
        Assert.Equal("https://Hexium/1.1.0", mod.Latest.DownloadUrl);
    }

    [Fact]
    public void ALiveListingBeatsADeprecatedOneEvenWhenTheDeprecatedOneIsNewer()
    {
        var catalog = new Catalog([
            Package(ModSource.Thunderstore, deprecated: true, versions: "2.0.0"),
            Package(ModSource.Hexium, versions: "1.0.0")]);

        Assert.Equal(ModSource.Hexium, catalog.Find("Owner-Mod")!.Source);
    }

    [Fact]
    public void OlderReleasesFromTheOtherSiteStayInstallable()
    {
        var catalog = new Catalog([
            Package(ModSource.Thunderstore, versions: ["0.9.0", "1.0.0"]),
            Package(ModSource.Hexium, versions: "1.1.0")]);

        var mod = catalog.Find("Owner-Mod")!;

        Assert.Equal(ModSource.Hexium, mod.Source);
        Assert.Equal(["0.9.0", "1.0.0", "1.1.0"], mod.Versions.Select(v => v.Version.ToString()).Order());
        Assert.Equal("https://Thunderstore/0.9.0", mod.Find(PackageVersion.Parse("0.9.0"))!.DownloadUrl);
    }

    [Fact]
    public void DistinctModsFromBothSitesAreAllListed()
    {
        var catalog = new Catalog([
            Package(ModSource.Thunderstore, name: "A", versions: "1.0.0"),
            Package(ModSource.Hexium, name: "B", versions: "1.0.0")]);

        Assert.Equal(2, catalog.Packages.Count);
    }

    [Fact]
    public void EachSiteHasItsOwnPageAndName()
    {
        Assert.Equal("https://thunderstore.io/c/valheim/p/Owner/Mod/", Package(ModSource.Thunderstore, versions: "1.0.0").PageUrl);
        Assert.Equal("https://valheim.hexium.gg/mods/Owner/Mod", Package(ModSource.Hexium, versions: "1.0.0").PageUrl);
        Assert.Equal("Hexium", Package(ModSource.Hexium, versions: "1.0.0").SourceName);
    }
}

public class HexiumClientTests
{
    // Shaped like a real Hexium response (no Last-Modified, a normal Thunderstore-style package).
    private const string HexiumPackages = """
        [ { "name": "Forge_of_Potential_Repairable_Failure", "full_name": "KernelPaniK-Forge_of_Potential_Repairable_Failure",
            "owner": "KernelPaniK", "uuid4": "00000d52-0000-4000-8000-000000000d52", "rating_score": 0,
            "is_deprecated": false, "categories": ["Client & Server"],
            "versions": [ { "description": "Keep your gear.", "icon": "https://cdn.hexium.gg/upload/3410/icon.png",
              "version_number": "0.3.0", "dependencies": ["denikson-BepInExPack_Valheim-5.4.2360"],
              "download_url": "https://cdn.hexium.gg/upload/3410/0.3.0.zip", "downloads": 0, "file_size": 44193 } ] } ]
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

    private static HttpResponseMessage Json(string text) =>
        new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task ReadsHexiumsCatalogFromItsOwnEndpointAndCacheFile()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => Json(HexiumPackages));
        var client = new ThunderstoreClient(new HttpClient(handler), dir.Path, source: ModSource.Hexium);

        var catalog = await client.LoadCatalogAsync();

        Assert.Equal(new Uri("https://valheim.hexium.gg/api/v1/package/"), handler.Requests[0].RequestUri);
        var mod = Assert.Single(catalog.Packages);
        Assert.Equal(ModSource.Hexium, mod.Source);
        Assert.Equal("KernelPaniK-Forge_of_Potential_Repairable_Failure", mod.FullName);
        Assert.Equal("denikson-BepInExPack_Valheim", Assert.Single(mod.Latest.Dependencies).FullName);
        Assert.True(File.Exists(System.IO.Path.Combine(dir.Path, "hexium-valheim-packages.json")));
        Assert.False(File.Exists(System.IO.Path.Combine(dir.Path, "valheim-packages.json")),
            "Hexium must not overwrite Thunderstore's cache");
    }

    [Fact]
    public async Task WithoutALastModifiedHeaderTheListIsFetchedAgainNextTime()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => Json(HexiumPackages));
        var client = new ThunderstoreClient(new HttpClient(handler), dir.Path, source: ModSource.Hexium);

        await client.LoadCatalogAsync();
        await client.LoadCatalogAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.Null(handler.Requests[1].Headers.IfModifiedSince);
        Assert.Equal(CatalogSource.Downloaded, client.LastSource);
    }

    [Fact]
    public async Task AnUnreachableHexiumFallsBackToTheSavedCopy()
    {
        using var dir = new TempDir();
        var up = true;
        var handler = new StubHandler(_ => up ? Json(HexiumPackages) : throw new HttpRequestException("offline"));
        var client = new ThunderstoreClient(new HttpClient(handler), dir.Path, source: ModSource.Hexium);
        await client.LoadCatalogAsync();

        up = false;
        var catalog = await client.LoadCatalogAsync();

        Assert.Single(catalog.Packages);
        Assert.Equal(CatalogSource.SavedCopy, client.LastSource);
    }

    [Fact]
    public async Task ReadsAHexiumReadmeFromHexium()
    {
        using var dir = new TempDir();
        var handler = new StubHandler(_ => Json("""{"markdown":"# Hello"}"""));
        var client = new ThunderstoreClient(new HttpClient(handler), dir.Path, source: ModSource.Hexium);

        var markdown = await client.GetReadmeAsync("KernelPaniK", "Forge", PackageVersion.Parse("0.3.0"));

        Assert.Equal("# Hello", markdown);
        Assert.Equal(
            new Uri("https://valheim.hexium.gg/api/experimental/package/KernelPaniK/Forge/0.3.0/readme/"),
            handler.Requests[0].RequestUri);
    }

    [Fact]
    public async Task ParseStampsTheSourceAndSkipsInsecureDownloadLinks()
    {
        const string json = """
            [ { "name": "Safe", "owner": "O", "versions": [
                { "version_number": "1.0.0", "dependencies": [], "download_url": "https://cdn.hexium.gg/a.zip", "file_size": 1 } ] },
              { "name": "Plain", "owner": "O", "versions": [
                { "version_number": "1.0.0", "dependencies": [], "download_url": "http://cdn.hexium.gg/b.zip", "file_size": 1 } ] },
              { "name": "Local", "owner": "O", "versions": [
                { "version_number": "1.0.0", "dependencies": [], "download_url": "file:///etc/passwd", "file_size": 1 } ] } ]
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        var catalog = await ThunderstoreClient.ParseCatalogAsync(stream, ModSource.Hexium);

        var safe = Assert.Single(catalog.Packages);
        Assert.Equal("O-Safe", safe.FullName);
        Assert.Equal(ModSource.Hexium, safe.Source);
    }
}

public class HexiumBrowseRowTests
{
    private static ModPackage Package(ModSource source) =>
        new("Owner", "Mod", "d", null, 0, false, [],
            [new ModVersion(PackageVersion.Parse("1.2.3"), "https://x/z", [], 2048)], Source: source);

    [Fact]
    public void AHexiumRowSaysSoInItsDetailsLineAndThunderstoreDoesNot()
    {
        var hexium = new MintHeimLoader.App.ViewModels.BrowseModViewModel(null!, Package(ModSource.Hexium), false);
        var thunderstore = new MintHeimLoader.App.ViewModels.BrowseModViewModel(null!, Package(ModSource.Thunderstore), false);

        Assert.StartsWith("Hexium  ·  v1.2.3", hexium.Meta);
        Assert.StartsWith("v1.2.3", thunderstore.Meta);
    }

    [Fact]
    public void TheDetailPanelPointsAtTheSiteThatPublishesTheMod()
    {
        var detail = (ModSource source) => new MintHeimLoader.App.ViewModels.ModDetailViewModel(
            null!, Package(source), false, null, _ => Task.FromResult<string?>(null));

        Assert.Equal("Hexium page", detail(ModSource.Hexium).PageButtonText);
        Assert.Equal("Thunderstore page", detail(ModSource.Thunderstore).PageButtonText);
    }
}
