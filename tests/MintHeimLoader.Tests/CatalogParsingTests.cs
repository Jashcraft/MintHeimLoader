using System.Text;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Tests;

public class CatalogParsingTests
{
    private const string Json = """
    [
      {
        "name": "Jotunn", "owner": "ValheimModding", "rating_score": 50, "is_deprecated": false,
        "categories": ["Libraries"], "unknown_field": {"ignored": true},
        "versions": [
          { "description": "Newest", "icon": "https://x/i.png", "version_number": "2.30.2",
            "dependencies": ["denikson-BepInExPack_Valheim-5.4.2360", "garbage"],
            "download_url": "https://x/2.30.2", "file_size": 10 },
          { "description": "Old", "version_number": "2.1.0", "dependencies": [],
            "download_url": "https://x/2.1.0", "file_size": 5 }
        ]
      },
      { "name": "NoVersions", "owner": "X", "versions": [] }
    ]
    """;

    [Fact]
    public async Task ParsesPackagesAndSkipsUnusableEntries()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Json));

        var catalog = await ThunderstoreClient.ParseCatalogAsync(stream);

        var jotunn = Assert.Single(catalog.Packages);
        Assert.Equal("ValheimModding-Jotunn", jotunn.FullName);
        Assert.Equal("Newest", jotunn.Description);
        Assert.Equal(2, jotunn.Versions.Count);
        Assert.Equal(PackageVersion.Parse("2.30.2"), jotunn.Latest.Version);
        Assert.Equal("denikson-BepInExPack_Valheim", Assert.Single(jotunn.Latest.Dependencies).FullName);
    }

    /// <summary>Set MINTHEIM_SAMPLE_CATALOG to a downloaded Thunderstore package list to run this.</summary>
    [Fact]
    public async Task ParsesRealCatalogDump()
    {
        var path = Environment.GetEnvironmentVariable("MINTHEIM_SAMPLE_CATALOG");
        if (path is null || !File.Exists(path)) return;

        await using var stream = File.OpenRead(path);
        var catalog = await ThunderstoreClient.ParseCatalogAsync(stream);

        Assert.True(catalog.Packages.Count > 1000);
        var bepinex = catalog.Find("denikson-BepInExPack_Valheim");
        Assert.NotNull(bepinex);

        // Every dependency of the newest Jotunn should resolve cleanly.
        var result = DependencyResolver.Resolve(catalog, [("ValheimModding-Jotunn", null)]);
        Assert.Empty(result.Missing);
        Assert.Contains(result.Install, i => i.Package.Name == "BepInExPack_Valheim");
    }

    [Fact]
    public void CaseVariantDuplicatesPreferTheLivePackage()
    {
        ModPackage Make(string name, bool deprecated, int versions) =>
            new("eideehi", name, "", null, 0, deprecated, [],
                Enumerable.Range(0, versions)
                    .Select(i => new ModVersion(new PackageVersion(1, 0, i), "u", [], 1)).ToList());

        var catalog = new Catalog([Make("better_portal", true, 1), Make("Better_Portal", false, 10)]);

        var package = Assert.Single(catalog.Packages);
        Assert.Equal("Better_Portal", package.Name);
    }

    [Fact]
    public async Task LookupIsCaseInsensitive()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(Json));
        var catalog = await ThunderstoreClient.ParseCatalogAsync(stream);

        Assert.NotNull(catalog.Find("valheimmodding-jotunn"));
    }
}
