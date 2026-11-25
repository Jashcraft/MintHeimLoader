using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Tests;

public class CatalogSearchTests
{
    private static ModPackage Pkg(
        string owner, string name, string description = "", int rating = 0, long downloads = 0,
        string updated = "2024-01-01", long size = 1000, bool deprecated = false, params string[] categories) =>
        new(owner, name, description, null, rating, deprecated, categories,
            [new ModVersion(new PackageVersion(1, 0, 0), "u", [], size)],
            downloads, DateTimeOffset.Parse(updated));

    private static readonly HashSet<string> NoneInstalled = new(StringComparer.OrdinalIgnoreCase);

    private static Catalog Sample() => new(
    [
        Pkg("RandyKnapp", "EpicLoot", "Adds loot drops and magic items", 370, 500_000, "2025-06-01", 32_000_000, false, "Misc", "Tweaks"),
        Pkg("MidnightMods", "EpicJewels", "More jewels for EpicLoot", 23, 20_000, "2026-01-01", 6_000_000, false, "Misc"),
        Pkg("ValheimModding", "Jotunn", "Library for mods", 900, 9_000_000, "2026-03-01", 2_000_000, false, "Libraries"),
        Pkg("Old", "Abandoned_Thing", "Epic but dead", 5, 100, "2020-01-01", 500, true, "Misc"),
        Pkg("RandyKnapp", "Ledger", "Tracks stuff", 10, 3_000, "2023-01-01", 800, false, "Tools"),
        Pkg("denikson", "BepInExPack_Valheim", "The loader", 1000, 99_000_000, "2026-01-01", 700_000, false, "Modpacks"),
    ]);

    private static string[] Names(IEnumerable<ModPackage> packages) => packages.Select(p => p.Name).ToArray();

    [Fact]
    public void EmptyQueryListsEverythingExceptDeprecatedAndTheLoaderPack() =>
        Assert.Equal(["Jotunn", "EpicLoot", "EpicJewels", "Ledger"],
            Names(CatalogSearch.Run(Sample(), new CatalogQuery(Sort: SortOrder.Rating), NoneInstalled)));

    [Fact]
    public void DeprecatedCanBeIncluded()
    {
        var result = CatalogSearch.Run(Sample(), new CatalogQuery(IncludeDeprecated: true), NoneInstalled);

        Assert.Contains("Abandoned_Thing", Names(result));
    }

    [Fact]
    public void EveryWordMustMatchAndNamesOutrankDescriptions()
    {
        var result = CatalogSearch.Run(Sample(), new CatalogQuery("epic"), NoneInstalled);

        // EpicLoot and EpicJewels match by name; nothing else non-deprecated mentions "epic".
        Assert.Equal(["EpicLoot", "EpicJewels"], Names(result));

        // EpicJewels still matches "epic loot" through its description, but ranks below the name match.
        Assert.Equal(["EpicLoot", "EpicJewels"], Names(CatalogSearch.Run(Sample(), new CatalogQuery("epic loot"), NoneInstalled)));
        Assert.Empty(CatalogSearch.Run(Sample(), new CatalogQuery("epic zzz"), NoneInstalled));
    }

    [Fact]
    public void MatchesAuthorsAndDescriptionsAndIgnoresCaseAndUnderscores()
    {
        Assert.Equal(["EpicLoot", "Ledger"],
            Names(CatalogSearch.Run(Sample(), new CatalogQuery("RANDYKNAPP"), NoneInstalled)));

        Assert.Equal(["Ledger"], Names(CatalogSearch.Run(Sample(), new CatalogQuery("tracks"), NoneInstalled)));

        var deprecated = new CatalogQuery("abandoned thing", IncludeDeprecated: true);
        Assert.Single(CatalogSearch.Run(Sample(), deprecated, NoneInstalled));
    }

    [Fact]
    public void NameMatchBeatsDescriptionMatchInBestMatch()
    {
        // "loot": EpicLoot has it in the name; EpicJewels only in its description ("EpicLoot").
        var result = CatalogSearch.Run(Sample(), new CatalogQuery("loot"), NoneInstalled);

        Assert.Equal(["EpicLoot", "EpicJewels"], Names(result));
    }

    [Fact]
    public void FiltersByCategoryAndAuthor()
    {
        Assert.Equal(["Ledger"],
            Names(CatalogSearch.Run(Sample(), new CatalogQuery(Category: "Tools"), NoneInstalled)));

        Assert.Equal(["EpicLoot", "EpicJewels"],
            Names(CatalogSearch.Run(Sample(), new CatalogQuery(Category: "misc", Sort: SortOrder.Rating), NoneInstalled)));

        Assert.Equal(["EpicLoot", "Ledger"],
            Names(CatalogSearch.Run(Sample(), new CatalogQuery(Author: "randyknapp", Sort: SortOrder.Rating), NoneInstalled)));
    }

    [Fact]
    public void FiltersByInstalledState()
    {
        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "RandyKnapp-EpicLoot" };

        Assert.Equal(["EpicLoot"],
            Names(CatalogSearch.Run(Sample(), new CatalogQuery(Installed: InstalledFilter.Installed), installed)));

        var notInstalled = CatalogSearch.Run(Sample(), new CatalogQuery(Installed: InstalledFilter.NotInstalled), installed);
        Assert.DoesNotContain("EpicLoot", Names(notInstalled));
        Assert.Equal(3, notInstalled.Count);
    }

    [Theory]
    [InlineData(SortOrder.Rating, "Jotunn", "EpicLoot", "EpicJewels", "Ledger")]
    [InlineData(SortOrder.Downloads, "Jotunn", "EpicLoot", "EpicJewels", "Ledger")]
    [InlineData(SortOrder.RecentlyUpdated, "Jotunn", "EpicJewels", "EpicLoot", "Ledger")]
    [InlineData(SortOrder.Name, "EpicJewels", "EpicLoot", "Jotunn", "Ledger")]
    [InlineData(SortOrder.Size, "EpicLoot", "EpicJewels", "Jotunn", "Ledger")]
    public void SortsBySelectedOrder(SortOrder sort, params string[] expected) =>
        Assert.Equal(expected, Names(CatalogSearch.Run(Sample(), new CatalogQuery(Sort: sort), NoneInstalled)));

    [Fact]
    public void ListsCategoriesAlphabetically() =>
        Assert.Equal(["Libraries", "Misc", "Modpacks", "Tools", "Tweaks"], CatalogSearch.Categories(Sample()));
}
