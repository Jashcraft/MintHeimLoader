using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintHeimLoader.Core.Thunderstore;

/// <summary>Where the package list used for the last <see cref="ThunderstoreClient.LoadCatalogAsync"/> came from.</summary>
public enum CatalogSource
{
    /// <summary>Thunderstore had a newer list, which was downloaded.</summary>
    Downloaded,

    /// <summary>Thunderstore confirmed the saved list is still current; nothing was downloaded.</summary>
    Unchanged,

    /// <summary>Thunderstore couldn't be reached, so the saved list was used as it is.</summary>
    SavedCopy,
}

/// <summary>
/// Talks to a Thunderstore-style v1 package API: Thunderstore itself, or Hexium, which publishes the same format.
/// Thunderstore's Valheim list is roughly 185 MB of JSON, so it is streamed to a cache file and parsed
/// incrementally rather than held as a string.
/// </summary>
public sealed class ThunderstoreClient
{
    public const string DefaultBaseUrl = "https://thunderstore.io";

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;
    private readonly string _community;

    public ThunderstoreClient(
        HttpClient http, string cacheDirectory, string community = "valheim", ModSource source = ModSource.Thunderstore)
    {
        _http = http;
        _cacheDirectory = cacheDirectory;
        _community = community;
        Source = source;
        if (_http.BaseAddress is null)
            _http.BaseAddress = new Uri(source == ModSource.Hexium ? $"https://{community}.hexium.gg" : DefaultBaseUrl);
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MintHeimLoader", "0.1"));
    }

    /// <summary>The site this client reads.</summary>
    public ModSource Source { get; }

    /// <summary>Set by <see cref="LoadCatalogAsync"/>.</summary>
    public CatalogSource LastSource { get; private set; }

    // Thunderstore keeps its original file name so existing caches are still used.
    private string CachePath => Path.Combine(_cacheDirectory,
        Source == ModSource.Hexium ? $"hexium-{_community}-packages.json" : $"{_community}-packages.json");
    private string CatalogPath => Source == ModSource.Hexium ? "/api/v1/package/" : $"/c/{_community}/api/v1/package/";
    private string StampPath => CachePath + ".last-modified";

    /// <summary>
    /// Downloads the package list unless the cached copy is still current, then parses it.
    /// </summary>
    public async Task<Catalog> LoadCatalogAsync(
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(_cacheDirectory);

        try
        {
            LastSource = await RefreshCacheAsync(progress, ct).ConfigureAwait(false);
        }
        // No network, a DNS failure, a timeout or a damaged download shouldn't lock you out of mods you've already browsed.
        catch (Exception ex) when (File.Exists(CachePath) && !ct.IsCancellationRequested
                                   && ex is HttpRequestException or TaskCanceledException or IOException or InvalidDataException)
        {
            LastSource = CatalogSource.SavedCopy;
        }

        await using var stream = File.OpenRead(CachePath);
        return await ParseCatalogAsync(stream, Source, ct).ConfigureAwait(false);
    }

    private async Task<CatalogSource> RefreshCacheAsync(IProgress<double>? progress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, CatalogPath);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        // The list is ~185 MB as plain JSON but ~15 MB gzipped. Decompressing here rather than via the handler
        // keeps Content-Length meaningful, so progress is measured against the bytes actually downloaded.
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));

        if (File.Exists(CachePath) && File.Exists(StampPath)
            && DateTimeOffset.TryParse(await File.ReadAllTextAsync(StampPath, ct).ConfigureAwait(false), out var since))
            request.Headers.IfModifiedSince = since;

        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotModified) return CatalogSource.Unchanged;
        response.EnsureSuccessStatusCode();

        // Write to a temp file first so a failed download never corrupts a good cache.
        var temp = CachePath + ".tmp";
        var total = response.Content.Headers.ContentLength;
        var gzipped = response.Content.Headers.ContentEncoding.Contains("gzip", StringComparer.OrdinalIgnoreCase);
        await using (var raw = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var counted = new CountingReadStream(raw, done =>
                     {
                         if (total is > 0) progress?.Report(Math.Min(1.0, (double)done / total.Value));
                     }))
        await using (var source = gzipped ? new GZipStream(counted, CompressionMode.Decompress) : (Stream)counted)
        await using (var target = File.Create(temp))
        {
            await source.CopyToAsync(target, 81920, ct).ConfigureAwait(false);
        }

        File.Move(temp, CachePath, overwrite: true);
        if (response.Content.Headers.LastModified is { } modified)
            await File.WriteAllTextAsync(StampPath, modified.ToString("R"), ct).ConfigureAwait(false);

        return CatalogSource.Downloaded;
    }

    /// <summary>Reports how many bytes have been read from the wrapped stream.</summary>
    private sealed class CountingReadStream(Stream inner, Action<long> onRead) : Stream
    {
        private long _total;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _total; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) =>
            Count(await inner.ReadAsync(buffer, ct).ConfigureAwait(false));

        private int Count(int read)
        {
            _total += read;
            onRead(_total);
            return read;
        }
    }

    public static Task<Catalog> ParseCatalogAsync(Stream json, CancellationToken ct = default) =>
        ParseCatalogAsync(json, ModSource.Thunderstore, ct);

    public static async Task<Catalog> ParseCatalogAsync(Stream json, ModSource source, CancellationToken ct = default)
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
                if (!PackageVersion.TryParse(v.VersionNumber, out var number) || !IsHttps(v.DownloadUrl)) continue;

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
                string.IsNullOrWhiteSpace(latest.WebsiteUrl) ? null : latest.WebsiteUrl, source));
        }

        return new Catalog(packages);
    }

    /// <summary>Downloads only come from secure addresses, whatever a package list says.</summary>
    private static bool IsHttps([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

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
    public async Task DownloadAsync(
        ModVersion version, string destination, CancellationToken ct = default, IProgress<double>? progress = null)
    {
        using var response = await _http
            .GetAsync(version.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".tmp";
        var total = response.Content.Headers.ContentLength;
        var lastPercent = -1;
        await using (var raw = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var source = new CountingReadStream(raw, done =>
                     {
                         // Whole percents only: a big mod is thousands of chunks, and nobody sees finer steps.
                         if (total is not > 0 || progress is null) return;
                         var percent = (int)Math.Min(100, done * 100 / total.Value);
                         if (percent == lastPercent) return;
                         lastPercent = percent;
                         progress.Report(percent / 100.0);
                     }))
        await using (var target = File.Create(temp))
            await source.CopyToAsync(target, 81920, ct).ConfigureAwait(false);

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
