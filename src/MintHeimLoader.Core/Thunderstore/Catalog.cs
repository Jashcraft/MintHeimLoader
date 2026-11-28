namespace MintHeimLoader.Core.Thunderstore;

/// <summary>Where a mod is published. Both sites speak the same package API.</summary>
public enum ModSource
{
    Thunderstore,
    Hexium,
}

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
    string? WebsiteUrl = null,
    ModSource Source = ModSource.Thunderstore)
{
    public string FullName => $"{Owner}-{Name}";

    /// <summary>The site that publishes the newest version, which is where the page and README come from.</summary>
    public string SourceName => Source.ToString();

    /// <summary>The mod's page on the site that publishes it (the "Valheim" community).</summary>
    public string PageUrl => Source == ModSource.Hexium
        ? $"https://valheim.hexium.gg/mods/{Owner}/{Name}"
        : $"https://thunderstore.io/c/valheim/p/{Owner}/{Name}/";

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
        // A mod can also be on both Thunderstore and Hexium, in which case the two listings are merged.
        _byFullName = packages
            .GroupBy(p => p.FullName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => Pick(g.ToList()), StringComparer.OrdinalIgnoreCase);
    }

    private static ModPackage Pick(List<ModPackage> listings)
    {
        var primary = listings
            .OrderBy(p => p.IsDeprecated)
            .ThenByDescending(p => p.Latest.Version) // a mod that moved sites is current only where it is still updated
            .ThenBy(p => p.Source)                   // a tie goes to Thunderstore
            .ThenByDescending(p => p.Versions.Count)
            .First();

        // Older releases may exist on only one site; keep them all so a saved profile can still install them.
        var others = listings.Where(p => !ReferenceEquals(p, primary) && p.Source != primary.Source).ToList();
        if (others.Count == 0) return primary;

        var known = primary.Versions.Select(v => v.Version).ToHashSet();
        var extra = others.SelectMany(p => p.Versions).Where(v => known.Add(v.Version)).ToList();
        return extra.Count == 0 ? primary : primary with { Versions = [.. primary.Versions, .. extra] };
    }

    public IReadOnlyCollection<ModPackage> Packages => _byFullName.Values;

    public ModPackage? Find(string fullName) =>
        _byFullName.GetValueOrDefault(fullName);
}
