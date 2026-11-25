using System.IO.Compression;

namespace MintHeimLoader.Core.Profiles;

/// <summary>
/// Extracts Thunderstore zips into a profile overlay following the usual BepInEx layout rules
/// (the same conventions r2modman and Thunderstore Mod Manager use).
/// </summary>
public sealed class ModInstaller
{
    public const string LoaderPackage = "denikson-BepInExPack_Valheim";
    private const string DisabledSuffix = ".old";

    private static readonly HashSet<string> PackagingFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "manifest.json", "icon.png", "readme.md", "changelog.md", "license", "license.md", "license.txt",
    };

    private static readonly HashSet<string> PerModFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "plugins", "patchers", "monomod",
    };

    private readonly ProfileStore _store;

    public ModInstaller(ProfileStore store) => _store = store;

    /// <summary>
    /// Maps one zip entry to a path inside the overlay, or null if the entry is packaging metadata.
    /// </summary>
    public static string? Route(string entryPath, string fullName)
    {
        var parts = entryPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        if (parts.Contains(".."))
            throw new InvalidDataException($"Zip entry '{entryPath}' tries to escape its folder.");

        // The loader pack ships everything inside one wrapper folder; unwrap it into the overlay root.
        if (string.Equals(fullName, LoaderPackage, StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length < 2) return null; // manifest.json, icon.png, README.md at the zip root
            return string.Join('/', parts[1..]);
        }

        if (parts.Length == 1 && PackagingFiles.Contains(parts[0])) return null;

        var first = parts[0];

        // Some mods ship a full BepInEx/ tree: merge it as-is.
        if (first.Equals("BepInEx", StringComparison.OrdinalIgnoreCase))
            return string.Join('/', parts);

        if (first.Equals("config", StringComparison.OrdinalIgnoreCase))
            return parts.Length == 1 ? null : "BepInEx/config/" + string.Join('/', parts[1..]);

        if (PerModFolders.Contains(first))
            return parts.Length == 1
                ? null
                : $"BepInEx/{first.ToLowerInvariant()}/{fullName}/" + string.Join('/', parts[1..]);

        // Anything else (usually loose .dll files) is a plugin.
        return $"BepInEx/plugins/{fullName}/" + string.Join('/', parts);
    }

    public InstalledMod Install(
        ProfileManifest profile, string fullName, string version, string zipPath, bool isDependency)
    {
        // Reinstalling or upgrading replaces the old files first.
        var existing = profile.Find(fullName);
        var wasEnabled = existing?.Enabled ?? true;
        var position = existing is null ? -1 : profile.Mods.IndexOf(existing);
        if (existing is not null) RemoveFiles(profile.Name, existing);

        var overlay = Path.GetFullPath(_store.OverlayPath(profile.Name));
        var files = new List<string>();

        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\')) continue; // directory entry

            var relative = Route(entry.FullName, fullName);
            if (relative is null) continue;

            var destination = Path.GetFullPath(Path.Combine(overlay, relative));
            if (!destination.StartsWith(overlay + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException($"Zip entry '{entry.FullName}' escapes the profile folder.");

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            entry.ExtractToFile(destination, overwrite: true);
            if (destination.EndsWith(".sh", StringComparison.OrdinalIgnoreCase)) ScriptPermissions.MakeExecutable(destination);
            files.Add(relative);
        }

        var mod = new InstalledMod
        {
            FullName = fullName,
            Version = version,
            Enabled = true,
            // A mod the user chose explicitly stays explicit even if something else also needs it.
            IsDependency = existing is { IsDependency: false } ? false : isDependency,
            Files = files,
        };

        if (position >= 0) profile.Mods[position] = mod;
        else profile.Mods.Add(mod);

        if (!wasEnabled) SetEnabled(profile, mod, false);

        _store.Save(profile);
        return mod;
    }

    public void Uninstall(ProfileManifest profile, string fullName)
    {
        var mod = profile.Find(fullName) ?? throw new KeyNotFoundException($"'{fullName}' is not installed.");
        RemoveFiles(profile.Name, mod);
        profile.Mods.Remove(mod);
        _store.Save(profile);
    }

    /// <summary>Disabling renames each .dll to .dll.old, which BepInEx ignores.</summary>
    public void SetEnabled(ProfileManifest profile, InstalledMod mod, bool enabled)
    {
        var overlay = _store.OverlayPath(profile.Name);

        foreach (var relative in mod.Files.Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
        {
            var active = Path.Combine(overlay, relative);
            var disabled = active + DisabledSuffix;

            if (enabled && File.Exists(disabled)) File.Move(disabled, active, overwrite: true);
            else if (!enabled && File.Exists(active)) File.Move(active, disabled, overwrite: true);
        }

        mod.Enabled = enabled;
        _store.Save(profile);
    }

    private void RemoveFiles(string profileName, InstalledMod mod)
    {
        var overlay = _store.OverlayPath(profileName);

        foreach (var relative in mod.Files)
        {
            var path = Path.Combine(overlay, relative);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + DisabledSuffix)) File.Delete(path + DisabledSuffix);
        }

        PruneEmptyDirectories(overlay);
    }

    private static void PruneEmptyDirectories(string root)
    {
        if (!Directory.Exists(root)) return;

        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
    }
}
