using System.Text.Json;

namespace MintHeimLoader.Core.Profiles;

/// <summary>
/// Profiles live under <c>&lt;root&gt;/profiles/&lt;name&gt;/</c>: a <c>profile.json</c> manifest plus an
/// <c>overlay</c> directory that mirrors what gets linked into the game folder (BepInEx/, winhttp.dll, ...).
/// </summary>
public sealed class ProfileStore
{
    private const string ManifestFile = "profile.json";
    private const string OverlayDir = "overlay";

    /// <summary>Folders with this prefix are imports still being built; they are never listed as profiles.</summary>
    public const string StagingPrefix = ".import-";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _profilesRoot;

    public ProfileStore(string dataRoot) => _profilesRoot = ProfilesFolder(dataRoot);

    /// <summary>The folder that holds every profile, under the app's data folder.</summary>
    public static string ProfilesFolder(string dataRoot) => Path.Combine(dataRoot, "profiles");

    public IReadOnlyList<string> List() =>
        !Directory.Exists(_profilesRoot)
            ? []
            : Directory.EnumerateDirectories(_profilesRoot)
                .Where(d => File.Exists(Path.Combine(d, ManifestFile)) && !Path.GetFileName(d)!.StartsWith(StagingPrefix))
                .Select(d => Path.GetFileName(d)!)
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();

    public bool Exists(string name) => File.Exists(Path.Combine(DirectoryFor(name), ManifestFile));

    public string OverlayPath(string name) => Path.Combine(DirectoryFor(name), OverlayDir);

    public ProfileManifest Create(string name)
    {
        if (Exists(name)) throw new InvalidOperationException($"A profile named '{name}' already exists.");

        Directory.CreateDirectory(OverlayPath(name));
        var manifest = new ProfileManifest { Name = name };
        Save(manifest);
        return manifest;
    }

    public ProfileManifest Load(string name)
    {
        var path = Path.Combine(DirectoryFor(name), ManifestFile);
        if (!File.Exists(path)) throw new FileNotFoundException($"No profile named '{name}'.", path);

        return JsonSerializer.Deserialize<ProfileManifest>(File.ReadAllText(path), Json)
               ?? throw new InvalidDataException($"Profile '{name}' has an unreadable manifest.");
    }

    public void Save(ProfileManifest manifest)
    {
        var dir = DirectoryFor(manifest.Name);
        Directory.CreateDirectory(dir);

        // Write-then-move so a crash never leaves a half-written manifest.
        var path = Path.Combine(dir, ManifestFile);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(manifest, Json));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Starts an empty profile that is invisible until <see cref="Promote"/> makes it real.</summary>
    public ProfileManifest CreateStaging() => Create(StagingPrefix + Guid.NewGuid().ToString("N")[..10]);

    /// <summary>
    /// Turns a finished staging profile into <paramref name="finalName"/>. With <paramref name="replace"/> the existing
    /// profile of that name is swapped out, and put back if the swap fails, so it is never left half-replaced.
    /// </summary>
    public void Promote(string staging, string finalName, bool replace)
    {
        if (finalName.StartsWith('.')) throw new ArgumentException("A profile name can't start with a dot.", nameof(finalName));

        var from = DirectoryFor(staging);
        var to = DirectoryFor(finalName);
        if (!Directory.Exists(from)) throw new DirectoryNotFoundException(from);

        string? backup = null;
        if (Directory.Exists(to))
        {
            if (!replace) throw new InvalidOperationException($"A profile named '{finalName}' already exists.");
            backup = to + ".replaced-" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(to, backup);
        }

        try
        {
            Directory.Move(from, to);
            var manifest = Load(finalName);
            manifest.Name = finalName;
            Save(manifest);
        }
        catch
        {
            if (Directory.Exists(to)) Directory.Delete(to, recursive: true);
            if (backup is not null) Directory.Move(backup, to);
            throw;
        }

        if (backup is not null)
        {
            try { Directory.Delete(backup, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Removes imports (and replaced-profile backups) left behind by a crash.</summary>
    public void DiscardLeftovers()
    {
        if (!Directory.Exists(_profilesRoot)) return;

        foreach (var dir in Directory.EnumerateDirectories(_profilesRoot))
        {
            var name = Path.GetFileName(dir);
            if (!name.StartsWith(StagingPrefix) && !name.Contains(".replaced-")) continue;

            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    public ProfileManifest Clone(string source, string newName)
    {
        if (Exists(newName)) throw new InvalidOperationException($"A profile named '{newName}' already exists.");

        var manifest = Load(source);
        CopyDirectory(OverlayPath(source), OverlayPath(newName));
        RemoveRunTraces(OverlayPath(newName)); // a copy hasn't been launched, so it shouldn't carry the original's log
        manifest.Name = newName;
        Save(manifest);
        return manifest;
    }

    /// <summary>Where BepInEx writes its log for a profile; it is overwritten on each launch.</summary>
    public string LogPath(string name) => Path.Combine(OverlayPath(name), "BepInEx", "LogOutput.log");

    /// <summary>
    /// Deletes every profile's BepInEx log, which is only a record of past launches. Mods and settings are untouched.
    /// Returns how many logs were removed.
    /// </summary>
    public int ClearLogs()
    {
        var removed = 0;
        foreach (var name in List())
        {
            var log = LogPath(name);
            if (!File.Exists(log)) continue;

            File.Delete(log);
            removed++;
        }

        return removed;
    }

    /// <summary>Whether a file is a log (BepInEx's, Unity's, or any <c>.log</c>), which never belongs in a shared profile.</summary>
    public static bool IsLogFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
               || name.Contains(".log.", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("LogOutput", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("output_log", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The log and BepInEx's rebuildable assembly cache: leftovers of running the game, not part of a profile.</summary>
    private static void RemoveRunTraces(string overlay)
    {
        var log = Path.Combine(overlay, "BepInEx", "LogOutput.log");
        if (File.Exists(log)) File.Delete(log);

        var cache = Path.Combine(overlay, "BepInEx", "cache");
        if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
    }

    public void Delete(string name)
    {
        var dir = DirectoryFor(name);
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    private string DirectoryFor(string name)
    {
        if (string.IsNullOrWhiteSpace(name)
            || name is "." or ".."
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException($"'{name}' is not a valid profile name.", nameof(name));

        return Path.Combine(_profilesRoot, name);
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        if (!Directory.Exists(source)) return;

        foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, dir)));

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
    }
}
