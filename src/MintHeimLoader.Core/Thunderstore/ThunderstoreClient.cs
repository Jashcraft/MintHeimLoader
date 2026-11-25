using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintHeimLoader.Core.Thunderstore;

/// <summary>
/// Talks to the Thunderstore v1 package API. The Valheim list is roughly 185 MB of JSON,
/// so it is streamed to a cache file and parsed incrementally rather than held as a string.
/// </summary>
public sealed class ThunderstoreClient
{
    public const string DefaultBaseUrl = "https://thunderstore.io";

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly string _community;

    public ThunderstoreClient(HttpClient http, string cacheDirectory, string community = "valheim")
    {
        _http = http;
        _cacheDirectory = cacheDirectory;
        _community = community;
        if (_http.BaseAddress is null) _http.BaseAddress = new Uri(DefaultBaseUrl);
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MintHeimLoader", "0.1"));
    }

    private string CachePath => Path.Combine(_cacheDirectory, $"{_community}-packages.json");
    private string StampPath => CachePath + ".last-modified";

    /// <summary>
    /// Downloads the package list unless the cached copy is still current, then parses it.
    /// </summary>
    public async Task<Catalog> LoadCatalogAsync(
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_cacheDirectory);
        await RefreshCacheAsync(progress, ct).ConfigureAwait(false);

        await using var stream = File.OpenRead(CachePath);
        return await ParseCatalogAsync(stream, ct).ConfigureAwait(false);
    }

    private async Task RefreshCacheAsync(IProgress<double>? progress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/c/{_community}/api/v1/package/");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (File.Exists(CachePath) && File.Exists(StampPath)
            && DateTimeOffset.TryParse(await File.ReadAllTextAsync(StampPath, ct).ConfigureAwait(false), out var since))
            request.Headers.IfModifiedSince = since;

        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified) return;
        response.EnsureSuccessStatusCode();

        // Write to a temp file first so a failed download never corrupts a good cache.
        var temp = CachePath + ".tmp";
        var total = response.Content.Headers.ContentLength;
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var target = File.Create(temp))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                done += read;
                if (total is > 0) progress?.Report((double)done / total.Value);
            }
        }

        File.Move(temp, CachePath, overwrite: true);
        if (response.Content.Headers.LastModified is { } modified)
            await File.WriteAllTextAsync(StampPath, modified.ToString("R"), ct).ConfigureAwait(false);
    }

    public static async Task<Catalog> ParseCatalogAsync(Stream json, CancellationToken ct = default)
    {
        var packages = new List<ModPackage>();

        await foreach (var dto in JsonSerializer
                           .DeserializeAsyncEnumerable<PackageDto>(json, JsonOptions, ct)
                           .ConfigureAwait(false))
        {
            if (dto?.Owner is null || dto.Name is null || dto.Versions is not { Count: > 0 }) continue;

            var versions = new List<ModVersion>(dto.Versions.Count);
            foreach (var v in dto.Versions)
            {
                if (!PackageVersion.TryParse(v.VersionNumber, out var number) || v.DownloadUrl is null) continue;

                var deps = new List<PackageReference>();
                foreach (var d in v.Dependencies ?? [])
                    if (PackageReference.TryParse(d, out var reference)) deps.Add(reference.Value);

                versions.Add(new ModVersion(number, v.DownloadUrl, deps, v.FileSize));
            }

            if (versions.Count == 0) continue;

            var latest = dto.Versions.MaxBy(v =>
                PackageVersion.TryParse(v.VersionNumber, out var n) ? n : default)!;
            DateTimeOffset.TryParse(dto.DateUpdated, out var updated);
            packages.Add(new ModPackage(
                dto.Owner, dto.Name, latest.Description ?? "", latest.Icon,
                dto.RatingScore, dto.IsDeprecated, dto.Categories ?? [], versions,
                dto.Versions.Sum(v => v.Downloads), updated,
                string.IsNullOrWhiteSpace(latest.WebsiteUrl) ? null : latest.WebsiteUrl));
        }

        return new Catalog(packages);
    }

    private readonly Dictionary<string, string?> _readmes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The mod's README as Markdown, or null if it has none. Results are remembered for the session.
    /// </summary>
    public async Task<string?> GetReadmeAsync(
        string owner, string name, PackageVersion version, CancellationToken ct = default)
    {
        var key = $"{owner}-{name}-{version}";
        lock (_readmes)
            if (_readmes.TryGetValue(key, out var cached)) return cached;

        using var response = await _http
            .GetAsync($"/api/experimental/package/{owner}/{name}/{version}/readme/", ct).ConfigureAwait(false);

        string? markdown = null;
        if (response.IsSuccessStatusCode)
        {
            await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(body, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("markdown", out var md) && md.ValueKind == JsonValueKind.String)
                markdown = md.GetString();
        }
        else if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }

        lock (_readmes) _readmes[key] = markdown;
        return markdown;
    }

    /// <summary>Downloads a specific version's zip to <paramref name="destination"/>.</summary>
    public async Task DownloadAsync(ModVersion version, string destination, CancellationToken ct = default)
    {
        using var response = await _http
            .GetAsync(version.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".tmp";
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var target = File.Create(temp))
            await source.CopyToAsync(target, ct).ConfigureAwait(false);

        File.Move(temp, destination, overwrite: true);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    // Only the fields we use; System.Text.Json skips the rest without allocating.
    private sealed class PackageDto
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("owner")] public string? Owner { get; set; }
        [JsonPropertyName("rating_score")] public int RatingScore { get; set; }
        [JsonPropertyName("is_deprecated")] public bool IsDeprecated { get; set; }
        [JsonPropertyName("categories")] public List<string>? Categories { get; set; }
        [JsonPropertyName("date_updated")] public string? DateUpdated { get; set; }
        [JsonPropertyName("versions")] public List<VersionDto>? Versions { get; set; }
    }

    private sealed class VersionDto
    {
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("icon")] public string? Icon { get; set; }
        [JsonPropertyName("version_number")] public string? VersionNumber { get; set; }
        [JsonPropertyName("dependencies")] public List<string>? Dependencies { get; set; }
        [JsonPropertyName("download_url")] public string? DownloadUrl { get; set; }
        [JsonPropertyName("file_size")] public long FileSize { get; set; }
        [JsonPropertyName("downloads")] public long Downloads { get; set; }
        [JsonPropertyName("website_url")] public string? WebsiteUrl { get; set; }
    }
}
