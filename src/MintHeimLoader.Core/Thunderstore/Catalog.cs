namespace MintHeimLoader.Core.Thunderstore;

public sealed record ModVersion(
    PackageVersion Version,
    string DownloadUrl,
    IReadOnlyList<PackageReference> Dependencies,
    long FileSize);

public sealed record ModPackage(
    string Owner,
    string Name,
    string Description,
    string? IconUrl,
    int RatingScore,
    bool IsDeprecated,
    IReadOnlyList<string> Categories,
    IReadOnlyList<ModVersion> Versions,
    long TotalDownloads = 0,
    DateTimeOffset DateUpdated = default,
    string? WebsiteUrl = null)
{
    public string FullName => $"{Owner}-{Name}";

    /// <summary>The mod's page on Thunderstore (the "Valheim" community).</summary>
    public string PageUrl => $"https://thunderstore.io/c/valheim/p/{Owner}/{Name}/";

    public ModVersion Latest => Versions.MaxBy(v => v.Version)!;

    public ModVersion? Find(PackageVersion version) =>
        Versions.FirstOrDefault(v => v.Version == version);
}

/// <summary>An in-memory, name-indexed view of a community's packages.</summary>
public sealed class Catalog
{
    private readonly Dictionary<string, ModPackage> _byFullName;

    public Catalog(IEnumerable<ModPackage> packages)
    {
        // Thunderstore names are case-insensitive but the dump contains a few case-variant
        // duplicates (e.g. "Better_Portal" and "better_portal"), usually one live and one deprecated.
        _byFullName = packages
            .GroupBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(p => p.IsDeprecated).ThenByDescending(p => p.Versions.Count).First(),
                StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyCollection<ModPackage> Packages => _byFullName.Values;

    public ModPackage? Find(string fullName) =>
        _byFullName.GetValueOrDefault(fullName);
}
