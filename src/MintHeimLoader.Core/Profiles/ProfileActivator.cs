using System.Text.Json;

namespace MintHeimLoader.Core.Profiles;

public sealed class ProfileActivationException(string message) : Exception(message);

/// <summary>
/// Hot-swaps profiles by symlinking each top-level entry of a profile overlay (BepInEx/, winhttp.dll,
/// doorstop_config.ini, ...) into the game folder. The links we create are recorded so they can be
/// removed again; real files and folders in the game directory are never touched.
/// </summary>
public sealed class ProfileActivator
{
    public const string LinkRecordFile = ".mintheimloader-links.json";

    private readonly string _gameDirectory;

    public ProfileActivator(string gameDirectory) => _gameDirectory = gameDirectory;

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
        try
        {
            foreach (var name in entries)
            {
                var source = Path.Combine(overlayPath, name);
                var target = Path.Combine(_gameDirectory, name);

                if (Directory.Exists(source)) Directory.CreateSymbolicLink(target, source);
                else File.CreateSymbolicLink(target, source);
                created.Add(name);
            }
        }
        catch
        {
            foreach (var name in created) File.Delete(Path.Combine(_gameDirectory, name));
            throw;
        }

        File.WriteAllText(RecordPath, JsonSerializer.Serialize(new LinkRecord(overlayPath, created)));
    }

    /// <summary>Removes every link we created. Anything that is no longer a symlink is left alone.</summary>
    public void Deactivate()
    {
        var record = ReadRecord();
        if (record is null) return;

        foreach (var name in record.Links)
        {
            var target = Path.Combine(_gameDirectory, name);
            if (IsLink(target)) File.Delete(target); // File.Delete removes a link without following it
        }

        File.Delete(RecordPath);
    }

    private LinkRecord? ReadRecord()
    {
        if (!File.Exists(RecordPath)) return null;

        try { return JsonSerializer.Deserialize<LinkRecord>(File.ReadAllText(RecordPath)); }
        catch (JsonException) { return null; }
    }

    private static bool IsLink(string path) =>
        new FileInfo(path).LinkTarget is not null || new DirectoryInfo(path).LinkTarget is not null;

    private sealed record LinkRecord(string Overlay, List<string> Links);
}
