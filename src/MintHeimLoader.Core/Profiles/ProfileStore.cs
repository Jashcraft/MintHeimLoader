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

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _profilesRoot;

    public ProfileStore(string dataRoot) => _profilesRoot = Path.Combine(dataRoot, "profiles");

    public IReadOnlyList<string> List() =>
        !Directory.Exists(_profilesRoot)
            ? []
            : Directory.EnumerateDirectories(_profilesRoot)
                .Where(d => File.Exists(Path.Combine(d, ManifestFile)))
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

    public ProfileManifest Clone(string source, string newName)
    {
        if (Exists(newName)) throw new InvalidOperationException($"A profile named '{newName}' already exists.");

        var manifest = Load(source);
        CopyDirectory(OverlayPath(source), OverlayPath(newName));
        manifest.Name = newName;
        Save(manifest);
        return manifest;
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
