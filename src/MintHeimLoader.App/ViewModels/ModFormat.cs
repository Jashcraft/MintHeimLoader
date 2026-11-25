using System;
using System.Linq;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.App.ViewModels;

/// <summary>Display strings shared by the Browse rows and the detail panel.</summary>
public static class ModFormat
{
    public static string Compact(long n) => n switch
    {
        >= 1_000_000 => $"{n / 1_000_000.0:0.#}M",
        >= 1_000 => $"{n / 1_000.0:0.#}k",
        _ => n.ToString(),
    };

    public static string Size(long bytes) => bytes switch
    {
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / 1024.0 / 1024.0:0.0} MB",
    };

    public static string Updated(DateTimeOffset date) => date == default ? "" : $"updated {date:yyyy-MM-dd}";

    public static string Rating(ModPackage p) => $"★ {p.RatingScore:N0}";

    public static string Downloads(ModPackage p) => $"{Compact(p.TotalDownloads)} downloads";

    /// <summary>One compact line: version, size, rating, downloads, last update.</summary>
    public static string Meta(ModPackage p) =>
        string.Join("  ·  ", new[]
        {
            $"v{p.Latest.Version}", Size(p.Latest.FileSize), Rating(p), Downloads(p), Updated(p.DateUpdated),
        }.Where(s => s.Length > 0));
}
