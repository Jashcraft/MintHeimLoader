namespace MintHeimLoader.Core.Profiles;

public enum ImportMode
{
    /// <summary>Make a new profile; the name must be free.</summary>
    CreateNew,

    /// <summary>Replace an existing profile completely, mods and settings.</summary>
    Replace,
}

/// <param name="Version">The version actually fetched, which differs from the requested one if that was removed.</param>
public sealed record FetchedMod(string ZipPath, string Version);

public enum ModImportState { Waiting, Downloading, Installed, Failed }

/// <summary>A step of an import, for showing progress.</summary>
/// <param name="Message">What is happening now, in words.</param>
/// <param name="Fraction">How far through the whole import, from 0 to 1.</param>
/// <param name="ModIndex">The mod this is about (its position in the file), or -1 for a step that isn't about one.</param>
/// <param name="ModFraction">While a mod downloads, how much of it has arrived, from 0 to 1.</param>
public sealed record ImportProgress(
    string Message, double Fraction, int ModIndex = -1, ModImportState State = ModImportState.Waiting, double ModFraction = 0);

/// <summary>Gets the zip for a mod, downloading it if needed and reporting how much has arrived; null if it can't be found.</summary>
public delegate Task<FetchedMod?> ModFetcher(ArchivedMod mod, IProgress<double> download, CancellationToken ct);

/// <param name="Completed">False when a replace was called off, leaving the existing profile untouched.</param>
/// <param name="Failed">Mods that couldn't be installed, each with the reason.</param>
public sealed record ImportResult(
    bool Completed, string ProfileName, int ModsInstalled, int ConfigFiles,
    IReadOnlyList<string> Failed, IReadOnlyList<string> Notes);

/// <summary>
/// Rebuilds a profile from an exported file: installs each mod at its recorded version (in the recorded load
/// order), then lays the saved settings over the top. Everything happens in a hidden staging profile and
/// only replaces the real one at the end, so a failed import can't damage what you already have.
/// </summary>
public sealed class ProfileImporter(ProfileStore store, ModInstaller installer)
{
    // Installing the mods is most of the work; the rest (settings, the final swap) is the last tenth.
    private const double ModsShare = 0.9;

    /// <param name="fetch">Supplied by the app so this class doesn't depend on the network.</param>
    public async Task<ImportResult> ImportAsync(
        string archivePath, ProfileArchive archive, string targetName, ImportMode mode,
        ModFetcher fetch,
        IProgress<ImportProgress>? progress = null, CancellationToken ct = default)
    {
        if (mode == ImportMode.CreateNew && store.Exists(targetName))
            throw new InvalidOperationException($"A profile named '{targetName}' already exists.");
        if (mode == ImportMode.Replace && !store.Exists(targetName))
            throw new InvalidOperationException($"There's no profile named '{targetName}' to replace.");

        var staging = store.CreateStaging();
        var promoted = false;
        try
        {
            var failed = new List<string>();
            var notes = new List<string>();
            var installed = 0;

            for (var i = 0; i < archive.Mods.Count; i++)
            {
                var mod = archive.Mods[i];
                var index = i;
                var total = archive.Mods.Count;
                var message = $"Installing {mod.FullName} ({i + 1}/{total})…";

                void Report(ModImportState state, double modFraction = 0) => progress?.Report(new ImportProgress(
                    message, (index + (state is ModImportState.Installed or ModImportState.Failed ? 1 : modFraction)) / total * ModsShare,
                    index, state, modFraction));

                Report(ModImportState.Downloading);
                try
                {
                    var fetched = await fetch(mod, new DirectProgress<double>(f => Report(ModImportState.Downloading, f)), ct).ConfigureAwait(false);
                    if (fetched is null)
                    {
                        failed.Add($"{mod.FullName} {mod.Version}: no longer on Thunderstore");
                        Report(ModImportState.Failed);
                        continue;
                    }

                    await Task.Run(() => installer.Install(staging, mod.FullName, fetched.Version, fetched.ZipPath, mod.IsDependency), ct)
                        .ConfigureAwait(false);
                    installed++;
                    Report(ModImportState.Installed);

                    if (fetched.Version != mod.Version)
                        notes.Add($"{mod.FullName} {mod.Version} is gone from Thunderstore, so {fetched.Version} was installed instead.");
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException
                                               || (ex is TaskCanceledException && !ct.IsCancellationRequested))
                {
                    failed.Add($"{mod.FullName} {mod.Version}: {ex.Message}");
                    Report(ModImportState.Failed);
                }
            }

            // Replacing a working profile with a damaged copy would be worse than doing nothing.
            if (mode == ImportMode.Replace && failed.Count > 0)
                return new ImportResult(false, targetName, installed, 0, failed, notes);

            progress?.Report(new ImportProgress("Applying settings…", ModsShare + 0.05));
            var configFiles = ProfileArchiveFile.ExtractConfig(archivePath, archive, store.OverlayPath(staging.Name));

            foreach (var mod in archive.Mods.Where(m => !m.Enabled))
            {
                if (staging.Find(mod.FullName) is { } entry) installer.SetEnabled(staging, entry, false);
            }

            store.Promote(staging.Name, targetName, replace: mode == ImportMode.Replace);
            promoted = true;
            progress?.Report(new ImportProgress("Done.", 1));
            return new ImportResult(true, targetName, installed, configFiles, failed, notes);
        }
        finally
        {
            if (!promoted) store.Delete(staging.Name);
        }
    }
}

/// <summary>Reports on the calling thread. Unlike <see cref="Progress{T}"/> it doesn't hop to another thread, so reports stay in order.</summary>
internal sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
