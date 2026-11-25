using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Tests;

public class DependencyResolverTests
{
    private static ModPackage Pkg(string owner, string name, params (string Version, string[] Deps)[] versions) =>
        new(owner, name, "", null, 0, false, [],
            versions.Select(v => new ModVersion(
                PackageVersion.Parse(v.Version),
                $"https://example/{owner}/{name}/{v.Version}",
                v.Deps.Select(d => PackageReference.TryParse(d, out var r) ? r.Value : throw new ArgumentException(d)).ToList(),
                1)).ToList());

    private static readonly string[] None = [];

    private static Catalog SampleCatalog() => new(
    [
        Pkg("denikson", "BepInExPack_Valheim", ("5.4.2300", None), ("5.4.2360", None)),
        Pkg("ValheimModding", "Jotunn", ("2.20.0", ["denikson-BepInExPack_Valheim-5.4.2300"]),
                                       ("2.30.2", ["denikson-BepInExPack_Valheim-5.4.2360"])),
        Pkg("Rand", "EpicLoot", ("1.0.0", ["ValheimModding-Jotunn-2.20.0", "denikson-BepInExPack_Valheim-5.4.2300"])),
        Pkg("Other", "Needy", ("1.0.0", ["ValheimModding-Jotunn-2.30.2"])),
        Pkg("Gone", "Broken", ("1.0.0", ["Nobody-DeletedLib-1.0.0"])),
        Pkg("Loop", "A", ("1.0.0", ["Loop-B-1.0.0"])),
        Pkg("Loop", "B", ("1.0.0", ["Loop-A-1.0.0"])),
    ]);

    [Theory]
    [InlineData("denikson-BepInExPack_Valheim-5.4.2360", "denikson", "BepInExPack_Valheim", "5.4.2360")]
    [InlineData("A-B-0.0.1", "A", "B", "0.0.1")]
    public void ParsesReferences(string text, string owner, string name, string version)
    {
        Assert.True(PackageReference.TryParse(text, out var r));
        Assert.Equal(new PackageReference(owner, name, PackageVersion.Parse(version)), r);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NoDashes")]
    [InlineData("Owner-Name")]
    [InlineData("Owner-Name-1.2")]
    public void RejectsMalformedReferences(string text) =>
        Assert.False(PackageReference.TryParse(text, out _));

    [Fact]
    public void ComparesVersionsNumericallyNotLexically() =>
        Assert.True(PackageVersion.Parse("1.10.0") > PackageVersion.Parse("1.9.9"));

    [Fact]
    public void InstallsDependenciesBeforeDependents()
    {
        var result = DependencyResolver.Resolve(SampleCatalog(), [("Rand-EpicLoot", null)]);

        var order = result.Install.Select(i => i.Package.FullName).ToList();
        Assert.Equal(["denikson-BepInExPack_Valheim", "ValheimModding-Jotunn", "Rand-EpicLoot"], order);
        Assert.False(result.Install[^1].IsDependency);
        Assert.All(result.Install.Take(2), i => Assert.True(i.IsDependency));
    }

    [Fact]
    public void PicksHighestVersionWhenModsDisagree()
    {
        // EpicLoot wants Jotunn 2.20.0 / BepInEx 2300, Needy wants Jotunn 2.30.2 (which wants BepInEx 2360).
        var result = DependencyResolver.Resolve(SampleCatalog(), [("Rand-EpicLoot", null), ("Other-Needy", null)]);

        Assert.Equal(PackageVersion.Parse("2.30.2"), result.Install.Single(i => i.Package.Name == "Jotunn").Version.Version);
        Assert.Equal(PackageVersion.Parse("5.4.2360"), result.Install.Single(i => i.Package.Name == "BepInExPack_Valheim").Version.Version);
        Assert.Contains(result.Conflicts, c => c.FullName == "ValheimModding-Jotunn");
    }

    [Fact]
    public void SkipsAlreadyInstalledPackagesAtSufficientVersion()
    {
        var installed = new Dictionary<string, PackageVersion>
        {
            ["denikson-BepInExPack_Valheim"] = PackageVersion.Parse("5.4.2360"),
        };

        var result = DependencyResolver.Resolve(SampleCatalog(), [("ValheimModding-Jotunn", null)], installed);

        Assert.Equal(["ValheimModding-Jotunn"], result.Install.Select(i => i.Package.FullName));
    }

    [Fact]
    public void UpgradesInstalledDependencyThatIsTooOld()
    {
        var installed = new Dictionary<string, PackageVersion>
        {
            ["denikson-BepInExPack_Valheim"] = PackageVersion.Parse("5.4.2300"),
        };

        var result = DependencyResolver.Resolve(SampleCatalog(), [("ValheimModding-Jotunn", null)], installed);

        Assert.Contains(result.Install, i =>
            i.Package.Name == "BepInExPack_Valheim" && i.Version.Version == PackageVersion.Parse("5.4.2360"));
    }

    [Fact]
    public void ReportsDependenciesMissingFromCatalog()
    {
        var result = DependencyResolver.Resolve(SampleCatalog(), [("Gone-Broken", null)]);

        Assert.Single(result.Missing);
        Assert.Equal("Nobody-DeletedLib", result.Missing[0].FullName);
        Assert.Single(result.Install);
    }

    [Fact]
    public void ReportsUnknownRootPackageAsMissing()
    {
        var result = DependencyResolver.Resolve(SampleCatalog(), [("Nope-Nothing", null)]);

        Assert.Empty(result.Install);
        Assert.Single(result.Missing);
    }

    [Fact]
    public void ToleratesDependencyCycles()
    {
        var result = DependencyResolver.Resolve(SampleCatalog(), [("Loop-A", null)]);

        Assert.Equal(2, result.Install.Count);
    }

    [Fact]
    public void FindsUpdatesAndDependents()
    {
        var catalog = SampleCatalog();
        var installed = new Dictionary<string, PackageVersion>
        {
            ["denikson-BepInExPack_Valheim"] = PackageVersion.Parse("5.4.2300"),
            ["ValheimModding-Jotunn"] = PackageVersion.Parse("2.30.2"),
        };

        var updates = DependencyResolver.FindUpdates(catalog, installed);
        Assert.Equal("denikson-BepInExPack_Valheim", Assert.Single(updates).FullName);

        Assert.Equal(["ValheimModding-Jotunn"],
            DependencyResolver.FindDependents(catalog, installed, "denikson-BepInExPack_Valheim"));
    }
}
