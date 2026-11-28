namespace MintHeimLoader.Core.Diagnostics;

/// <summary>
/// How Valheim runs on this machine, which decides how BepInEx has to be hooked in. Valheim ships a native
/// Linux build, and Steam uses it unless the user forces a Proton version for the game.
/// </summary>
public enum LaunchMode
{
    /// <summary>The Windows build under Proton/Wine: BepInEx loads through the <c>winhttp.dll</c> override.</summary>
    Proton,

    /// <summary>The native <c>valheim.x86_64</c>: BepInEx loads through <c>start_game_bepinex.sh</c>.</summary>
    Native,

    /// <summary>Valheim on Windows: <c>winhttp.dll</c> in the game folder loads BepInEx, with no launch option needed.</summary>
    Windows,
}

public static class LaunchModeDetector
{
    public const string NativeExecutable = "valheim.x86_64";

    /// <param name="windows">Whether this is Windows; by default whatever system we are running on.</param>
    public static LaunchMode Detect(string? gameDirectory, string appId, IEnumerable<string> steamRoots, bool? windows = null)
    {
        if (windows ?? OperatingSystem.IsWindows()) return LaunchMode.Windows;

        var hasNativeBuild = gameDirectory is not null && File.Exists(Path.Combine(gameDirectory, NativeExecutable));
        if (!hasNativeBuild) return LaunchMode.Proton;

        return ForcesCompatTool(appId, steamRoots) ? LaunchMode.Proton : LaunchMode.Native;
    }

    /// <summary>True if Steam's config.vdf maps this game to a compatibility tool (Proton).</summary>
    private static bool ForcesCompatTool(string appId, IEnumerable<string> steamRoots)
    {
        foreach (var root in steamRoots)
        {
            var file = Path.Combine(root, "config", "config.vdf");
            if (!File.Exists(file)) continue;

            try
            {
                var mapping = FindBlock(Vdf.Parse(File.ReadAllText(file)), "CompatToolMapping");
                if (!string.IsNullOrWhiteSpace(mapping?.Block(appId)?.Text("name"))) return true;
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                // Unreadable config: assume the default, which is the native build.
            }
        }

        return false;
    }

    private static VdfBlock? FindBlock(VdfBlock block, string name)
    {
        if (block.Block(name) is { } found) return found;

        foreach (var child in block.Values.OfType<VdfBlock>())
            if (FindBlock(child, name) is { } nested)
                return nested;

        return null;
    }
}
