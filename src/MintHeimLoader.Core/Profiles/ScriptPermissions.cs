namespace MintHeimLoader.Core.Profiles;

/// <summary>
/// Thunderstore zips don't carry Unix permission bits, so a pack's shell scripts (BepInEx's
/// <c>start_game_bepinex.sh</c>) extract as plain non-executable files and Steam then can't run them.
/// </summary>
public static class ScriptPermissions
{
    private const UnixFileMode Executable = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    public static bool IsExecutable(string path) =>
        OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;

    public static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | Executable);
    }

    /// <summary>Marks every <c>.sh</c> file under <paramref name="overlay"/> executable. Returns how many changed.</summary>
    public static int FixOverlay(string overlay)
    {
        if (OperatingSystem.IsWindows() || !Directory.Exists(overlay)) return 0;

        var changed = 0;
        foreach (var script in Directory.EnumerateFiles(overlay, "*.sh", SearchOption.AllDirectories))
        {
            if (IsExecutable(script)) continue;
            MakeExecutable(script);
            changed++;
        }

        return changed;
    }
}
