using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using MintHeimLoader.Core.Thunderstore;

namespace MintHeimLoader.Core.Profiles;

/// <summary>A profile file that can't be used. Its message is written for the person who picked the file.</summary>
public sealed class ProfileArchiveException(string message, Exception? inner = null) : IOException(message, inner);

public sealed record ArchivedMod(string FullName, string Version, bool Enabled, bool IsDependency);

/// <summary>What an exported profile file contains, read and validated but not yet applied.</summary>
/// <param name="ConfigFiles">Paths relative to <c>BepInEx/config</c>, using forward slashes.</param>
public sealed record ProfileArchive(
    string Name,
    DateTimeOffset ExportedAt,
    IReadOnlyList<ArchivedMod> Mods,
    IReadOnlyList<string> ConfigFiles,
    long ConfigBytes);

/// <summary>What <see cref="ProfileArchiveFile.Export"/> wrote.</summary>
public sealed record ExportSummary(int Mods, int ConfigFiles, int SkippedFiles);

/// <summary>
/// The shareable profile file (<c>.mhprofile</c>, a zip). It is a recipe rather than a copy: the exact mod
/// versions, which are enabled, their load order, and every settings file. Mods themselves are fetched from
/// Thunderstore on import, which keeps the file small (one mod alone can be 180 MB).
/// A file from someone else is untrusted, so reading it checks every name and size before anything is written.
/// </summary>
public static partial class ProfileArchiveFile
{
    public const string Extension = ".mhprofile";
    public const int CurrentFormat = 1;

    private const string ManifestEntry = "mintheimloader-profile.json";
    private const string ConfigPrefix = "config/";
    private const string ConfigRoot = "BepInEx/config";

    private const int MaxMods = 500;
    private const int MaxConfigFiles = 1000;
    private const long MaxManifestBytes = 2 * 1024 * 1024;
    private const long MaxFileBytes = 8 * 1024 * 1024;
    private const long MaxTotalBytes = 40 * 1024 * 1024;

    // Settings are text. Anything else (a stray .dll, a script) is left out of exports and refused on import.
    private static readonly HashSet<string> SettingsExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cfg", ".json", ".yml", ".yaml", ".txt", ".xml", ".ini", ".toml", ".conf", ".csv", ".md",
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    [GeneratedRegex(@"^[A-Za-z0-9_]+-[A-Za-z0-9_]+$")]
    private static partial Regex PackageName();

    // ---- export ----------------------------------------------------------------------------------

    public static ExportSummary Export(ProfileStore store, ProfileManifest profile, string destination)
    {
        var configDir = Path.Combine(store.OverlayPath(profile.Name), ConfigRoot.Replace('/', Path.DirectorySeparatorChar));
        var included = new List<(string Relative, string Path)>();
        var skipped = 0;

        if (Directory.Exists(configDir))
        {
            foreach (var file in Directory.EnumerateFiles(configDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var info = new FileInfo(file);
                // A link could point anywhere on disk; never follow one into an export that gets shared.
                if (info.LinkTarget is not null || ProfileStore.IsLogFile(file) || !IsSettingsFile(file) || info.Length > MaxFileBytes) { skipped++; continue; }

                included.Add((Path.GetRelativePath(configDir, file).Replace(Path.DirectorySeparatorChar, '/'), file));
            }
        }

        var manifest = new ArchiveManifest
        {
            Format = CurrentFormat,
            Name = profile.Name,
            ExportedAt = DateTimeOffset.UtcNow,
            Mods = profile.Mods.Select(m => new ArchivedModDto
            {
                FullName = m.FullName, Version = m.Version, Enabled = m.Enabled, IsDependency = m.IsDependency,
            }).ToList(),
        };

        var temp = destination + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(ManifestEntry, CompressionLevel.Optimal);
                using (var writer = new StreamWriter(entry.Open()))
                    writer.Write(JsonSerializer.Serialize(manifest, Json));

                foreach (var (relative, path) in included)
                    zip.CreateEntryFromFile(path, ConfigPrefix + relative, CompressionLevel.Optimal);
            }

            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }

        return new ExportSummary(profile.Mods.Count, included.Count, skipped);
    }

    // ---- read ------------------------------------------------------------------------------------

    /// <exception cref="ProfileArchiveException">The file isn't a usable profile; the message says why.</exception>
    public static ProfileArchive Read(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return Validate(zip);
        }
        catch (ProfileArchiveException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            // Not a zip at all, or one that is truncated or damaged.
            throw new ProfileArchiveException("That isn't a MintHeimLoader profile file.", ex);
        }
    }

    private static ProfileArchive Validate(ZipArchive zip)
    {
        var manifestEntry = zip.GetEntry(ManifestEntry)
                            ?? throw new ProfileArchiveException("This isn't a MintHeimLoader profile file (no profile description inside).");
        if (manifestEntry.Length > MaxManifestBytes)
            throw new ProfileArchiveException("The profile description inside is unreasonably large.");

        ArchiveManifest manifest;
        try
        {
            using var stream = manifestEntry.Open();
            manifest = JsonSerializer.Deserialize<ArchiveManifest>(stream, Json)
                       ?? throw new ProfileArchiveException("The profile description inside is empty.");
        }
        catch (JsonException)
        {
            throw new ProfileArchiveException("The profile description inside is damaged.");
        }

        if (manifest.Format > CurrentFormat)
            throw new ProfileArchiveException("This profile was exported by a newer version of MintHeimLoader. Update the app to import it.");
        if (manifest.Format < 1) throw new ProfileArchiveException("The profile description inside is damaged.");

        var mods = ValidateMods(manifest.Mods ?? []);
        var (files, bytes) = ValidateConfigEntries(zip);

        var name = (manifest.Name ?? "").Trim();
        return new ProfileArchive(name.Length == 0 ? "Imported profile" : name, manifest.ExportedAt, mods, files, bytes);
    }

    private static List<ArchivedMod> ValidateMods(List<ArchivedModDto> dtos)
    {
        if (dtos.Count > MaxMods) throw new ProfileArchiveException($"This profile lists {dtos.Count} mods, which is more than expected.");

        var mods = new List<ArchivedMod>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dto in dtos)
        {
            if (dto.FullName is null || !PackageName().IsMatch(dto.FullName))
                throw new ProfileArchiveException($"The mod name '{dto.FullName}' isn't a valid Thunderstore package name.");
            if (!PackageVersion.TryParse(dto.Version, out _))
                throw new ProfileArchiveException($"{dto.FullName} has an invalid version '{dto.Version}'.");

            if (seen.Add(dto.FullName))
                mods.Add(new ArchivedMod(dto.FullName, dto.Version!, dto.Enabled, dto.IsDependency));
        }

        return mods;
    }

    private static (List<string> Files, long Bytes) ValidateConfigEntries(ZipArchive zip)
    {
        var files = new List<string>();
        long total = 0;

        foreach (var entry in zip.Entries)
        {
            if (entry.FullName == ManifestEntry || entry.FullName.EndsWith('/')) continue;

            var relative = SafeConfigPath(entry.FullName)
                           ?? throw new ProfileArchiveException($"The file contains an unsafe or unexpected path ('{entry.FullName}'), so it was refused.");

            if (ProfileStore.IsLogFile(relative)) continue; // logs aren't part of a profile; ignore ones other tools packed in

            if (!IsSettingsFile(relative))
                throw new ProfileArchiveException($"The file contains '{entry.FullName}', which isn't a settings file, so it was refused.");
            if (entry.Length > MaxFileBytes)
                throw new ProfileArchiveException($"'{entry.FullName}' is too large to be a settings file.");

            total += entry.Length;
            if (files.Count + 1 > MaxConfigFiles || total > MaxTotalBytes)
                throw new ProfileArchiveException("The file contains far more settings data than expected, so it was refused.");

            files.Add(relative);
        }

        return (files, total);
    }

    /// <summary>
    /// The path under <c>BepInEx/config</c> for a zip entry named <c>config/...</c>, or null if the name is
    /// anything else: absolute, backslashed, containing "..", empty segments or a drive.
    /// </summary>
    public static string? SafeConfigPath(string entryName)
    {
        if (!entryName.StartsWith(ConfigPrefix, StringComparison.Ordinal)) return null;
        if (entryName.Contains('\\') || entryName.Contains('\0') || entryName.Contains(':')) return null;

        var relative = entryName[ConfigPrefix.Length..];
        var segments = relative.Split('/');
        if (segments.Any(s => s.Length == 0 || s is "." or ".." || s.Trim() != s)) return null;

        return relative;
    }

    private static bool IsSettingsFile(string path) => SettingsExtensions.Contains(Path.GetExtension(path));

    // ---- apply -----------------------------------------------------------------------------------

    /// <summary>
    /// Writes the archive's settings files into <paramref name="overlay"/>'s BepInEx/config, replacing any
    /// defaults a mod brought. Sizes are enforced while copying, since a zip can misstate its own lengths.
    /// </summary>
    public static int ExtractConfig(string archivePath, ProfileArchive archive, string overlay)
    {
        var root = Path.GetFullPath(Path.Combine(overlay, ConfigRoot.Replace('/', Path.DirectorySeparatorChar)));
        using var zip = ZipFile.OpenRead(archivePath);
        long total = 0;
        var written = 0;

        foreach (var relative in archive.ConfigFiles)
        {
            var entry = zip.GetEntry(ConfigPrefix + relative)
                        ?? throw new ProfileArchiveException($"'{relative}' is missing from the file.");

            var destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new ProfileArchiveException($"'{relative}' escapes the profile folder.");

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var source = entry.Open();
            using var target = File.Create(destination);

            var buffer = new byte[81920];
            long fileBytes = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                fileBytes += read;
                total += read;
                if (fileBytes > MaxFileBytes || total > MaxTotalBytes)
                    throw new ProfileArchiveException($"'{relative}' is larger than it claimed to be, so the import was stopped.");
                target.Write(buffer, 0, read);
            }

            written++;
        }

        return written;
    }

    // ---- file format -----------------------------------------------------------------------------

    private sealed class ArchiveManifest
    {
        public int Format { get; set; }
        public string? Name { get; set; }
        public DateTimeOffset ExportedAt { get; set; }
        public List<ArchivedModDto>? Mods { get; set; }
    }

    private sealed class ArchivedModDto
    {
        public string? FullName { get; set; }
        public string? Version { get; set; }
        public bool Enabled { get; set; } = true;
        public bool IsDependency { get; set; }
    }
}
