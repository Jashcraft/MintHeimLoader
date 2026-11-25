using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Core.Thunderstore;

public enum SortOrder { BestMatch, Rating, Downloads, RecentlyUpdated, Name, Size }

public enum InstalledFilter { All, NotInstalled, Installed }

public sealed record CatalogQuery(
    string Text = "",
    string? Category = null,
    string? Author = null,
    InstalledFilter Installed = InstalledFilter.All,
    SortOrder Sort = SortOrder.BestMatch,
    bool IncludeDeprecated = false);

public static class CatalogSearch
{
    /// <summary>
    /// Filters and sorts the catalog. Every word in the search text must appear in the mod's name,
    /// author or description; name matches rank above author matches, which rank above description matches.
    /// The loader pack is never listed because it is installed automatically.
    /// </summary>
    public static IReadOnlyList<ModPackage> Run(
        Catalog catalog, CatalogQuery query, IReadOnlySet<string> installed)
    {
        var words = query.Text
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Replace('_', ' '))
            .ToArray();

        var matches = new List<(ModPackage Package, int Tier)>();

        foreach (var package in catalog.Packages)
        {
            if (package.FullName.Equals(ModInstaller.LoaderPackage, StringComparison.OrdinalIgnoreCase)) continue;
            if (package.IsDeprecated && !query.IncludeDeprecated) continue;

            if (query.Category is not null
                && !package.Categories.Contains(query.Category, StringComparer.OrdinalIgnoreCase)) continue;

            if (query.Author is not null
                && !package.Owner.Equals(query.Author, StringComparison.OrdinalIgnoreCase)) continue;

            var isInstalled = installed.Contains(package.FullName);
            if (query.Installed == InstalledFilter.Installed && !isInstalled) continue;
            if (query.Installed == InstalledFilter.NotInstalled && isInstalled) continue;

            var tier = Tier(package, words);
            if (tier < 0) continue;

            matches.Add((package, tier));
        }

        IOrderedEnumerable<(ModPackage Package, int Tier)> ordered = query.Sort switch
        {
            SortOrder.Rating => matches.OrderByDescending(m => m.Package.RatingScore)
                .ThenByDescending(m => m.Package.TotalDownloads),
            SortOrder.Downloads => matches.OrderByDescending(m => m.Package.TotalDownloads),
            SortOrder.RecentlyUpdated => matches.OrderByDescending(m => m.Package.DateUpdated),
            SortOrder.Name => matches.OrderBy(m => m.Package.Name, StringComparer.OrdinalIgnoreCase),
            SortOrder.Size => matches.OrderByDescending(m => m.Package.Latest.FileSize),
            _ => matches.OrderByDescending(m => m.Tier).ThenByDescending(m => m.Package.RatingScore),
        };

        return ordered
            .ThenBy(m => m.Package.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(m => m.Package)
            .ToList();
    }

    /// <summary>All categories in use, alphabetically.</summary>
    public static IReadOnlyList<string> Categories(Catalog catalog) =>
        catalog.Packages
            .SelectMany(p => p.Categories)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>4 = name starts with the first word, 3 = name, 2 = name or author, 1 = anywhere, -1 = no match.</summary>
    private static int Tier(ModPackage package, string[] words)
    {
        if (words.Length == 0) return 0;

        var name = package.Name.Replace('_', ' ');
        if (words.All(w => name.Contains(w, StringComparison.OrdinalIgnoreCase)))
            return name.StartsWith(words[0], StringComparison.OrdinalIgnoreCase) ? 4 : 3;

        var nameAndAuthor = name + " " + package.Owner;
        if (words.All(w => nameAndAuthor.Contains(w, StringComparison.OrdinalIgnoreCase))) return 2;

        var everything = nameAndAuthor + " " + package.Description;
        return words.All(w => everything.Contains(w, StringComparison.OrdinalIgnoreCase)) ? 1 : -1;
    }
}
