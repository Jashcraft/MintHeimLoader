using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;

namespace MintHeimLoader.Core.Profiles;

public sealed class ProfileActivationException(string message) : Exception(message);

/// <summary>
/// Hot-swaps profiles by linking each top-level entry of a profile overlay (BepInEx/, winhttp.dll,
/// doorstop_config.ini, ...) into the game folder. The links we create are recorded so they can be
/// removed again; real files and folders in the game directory are never touched.
/// </summary>
/// <remarks>
/// Folders are symlinks on Linux and junctions on Windows. Loose files are symlinks on Linux; on Windows, where
/// symlinks need elevated rights, they are copied instead and removed again only if they are still unchanged.
/// </remarks>
public sealed class ProfileActivator
{
    public const string LinkRecordFile = ".mintheimloader-links.json";

    private readonly string _gameDirectory;
    private readonly bool _copyFiles;

    /// <param name="copyFiles">Copy loose files instead of symlinking them; by default only on Windows.</param>
    public ProfileActivator(string gameDirectory, bool? copyFiles = null)
    {
        _gameDirectory = gameDirectory;
        _copyFiles = copyFiles ?? OperatingSystem.IsWindows();
    }

    private string RecordPath => Path.Combine(_gameDirectory, LinkRecordFile);

    /// <summary>The overlay currently linked into the game folder, or null if none.</summary>
    public string? ActiveOverlay => ReadRecord()?.Overlay;

    public void Activate(string overlayPath)
    {
        overlayPath = Path.GetFullPath(overlayPath);
        if (!Directory.Exists(overlayPath)) throw new DirectoryNotFoundException(overlayPath);

        Deactivate();

        // Profiles installed before scripts were made executable are repaired here.
        ScriptPermissions.FixOverlay(overlayPath);

        var entries = Directory.EnumerateFileSystemEntries(overlayPath).Select(Path.GetFileName).OfType<string>().ToList();

        // Check everything before creating anything so a conflict leaves the game folder untouched.
        foreach (var name in entries)
        {
            var target = Path.Combine(_gameDirectory, name);
            if (File.Exists(target) || Directory.Exists(target) || IsLink(target))
                throw new ProfileActivationException(
                    $"'{name}' already exists in the game folder and was not created by MintHeimLoader. " +
                    "Move or delete it (for example a manual BepInEx install) and try again.");
        }

        var created = new List<string>();
        var copies = new Dictionary<string, string>();
        try
        {
            foreach (var name in entries)
            {
                var source = Path.Combine(overlayPath, name);
                var target = Path.Combine(_gameDirectory, name);

                if (Directory.Exists(source))
                {
                    DirectoryLink.Create(target, source);
                }
                else if (_copyFiles)
                {
                    File.Copy(source, target);
                    copies[name] = HashOf(target);
                }
                else
                {
                    File.CreateSymbolicLink(target, source);
                }

                created.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            foreach (var name in created) Remove(name, copies);
            throw new ProfileActivationException($"Couldn't link the profile into the game folder: {ex.Message}");
        }

        File.WriteAllText(RecordPath, JsonSerializer.Serialize(new LinkRecord(overlayPath, created, copies)));
    }

    /// <summary>Removes every link or copy we created. Anything we didn't create, or that was changed since, is left alone.</summary>
    public void Deactivate()
    {
        var record = ReadRecord();
        if (record is null) return;

        foreach (var name in record.Links) Remove(name, record.Copies ?? []);

        File.Delete(RecordPath);
    }

    /// <summary>
    /// The entries of <paramref name="overlayPath"/> that are not properly in the game folder: missing, pointing
    /// somewhere else, or (for copies) different from the profile's file.
    /// </summary>
    public List<string> BrokenEntries(string overlayPath)
    {
        overlayPath = Path.GetFullPath(overlayPath);
        var broken = new List<string>();
        var copies = ReadRecord()?.Copies ?? [];

        foreach (var entry in Directory.EnumerateFileSystemEntries(overlayPath))
        {
            var name = Path.GetFileName(entry);
            var target = Path.Combine(_gameDirectory, name);

            if (DirectoryLink.TargetOf(target) is { } linked) { if (!PathUtil.Same(linked, entry)) broken.Add(name); }
            else if (copies.ContainsKey(name) && File.Exists(entry) && File.Exists(target) && HashOf(target) == HashOf(entry)) { }
            else broken.Add(name);
        }

        return broken;
    }

    private void Remove(string name, IReadOnlyDictionary<string, string> copies)
    {
        var target = Path.Combine(_gameDirectory, name);

        if (copies.TryGetValue(name, out var hash))
        {
            if (File.Exists(target) && HashOf(target) == hash) File.Delete(target);
        }
        else if (IsLink(target))
        {
            DirectoryLink.Remove(target);
        }
    }

    private LinkRecord? ReadRecord()
    {
        if (!File.Exists(RecordPath)) return null;

        try { return JsonSerializer.Deserialize<LinkRecord>(File.ReadAllText(RecordPath)); }
        catch (JsonException) { return null; }
    }

    private static string HashOf(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static bool IsLink(string path) => DirectoryLink.TargetOf(path) is not null;

    /// <param name="Links">Every entry we put in the game folder, links and copies alike.</param>
    /// <param name="Copies">The copied entries and the hash each had when copied (absent in records from older versions).</param>
    private sealed record LinkRecord(string Overlay, List<string> Links, Dictionary<string, string>? Copies = null);
}
