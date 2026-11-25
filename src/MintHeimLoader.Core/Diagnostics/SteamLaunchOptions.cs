namespace MintHeimLoader.Core.Diagnostics;

/// <param name="ConfigFound">At least one Steam <c>localconfig.vdf</c> was found and readable.</param>
/// <param name="Options">The launch options saved for the game, or null if none are set.</param>
public sealed record LaunchOptionsLookup(bool ConfigFound, string? Options)
{
    public static readonly LaunchOptionsLookup Unknown = new(false, null);
}

/// <summary>Reads a game's launch options from Steam's per-user <c>localconfig.vdf</c>.</summary>
public static class SteamLaunchOptions
{
    public static LaunchOptionsLookup Find(string appId, IEnumerable<string> steamRoots)
    {
        var configFound = false;

        foreach (var root in steamRoots)
        {
            var userdata = Path.Combine(root, "userdata");
            if (!Directory.Exists(userdata)) continue;

            foreach (var user in Directory.EnumerateDirectories(userdata))
            {
                var file = Path.Combine(user, "config", "localconfig.vdf");
                if (!File.Exists(file)) continue;

                try
                {
                    var options = Read(File.ReadAllText(file), appId);
                    configFound = true;
                    if (!string.IsNullOrWhiteSpace(options)) return new LaunchOptionsLookup(true, options.Trim());
                }
                catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
                {
                    // A damaged or locked file for one account shouldn't hide the others.
                }
            }
        }

        return new LaunchOptionsLookup(configFound, null);
    }

    /// <summary>Extracts <paramref name="appId"/>'s LaunchOptions from the text of a localconfig.vdf.</summary>
    public static string? Read(string vdfText, string appId) =>
        FindApp(Vdf.Parse(vdfText), appId)?.Text("LaunchOptions");

    // The app lives at Software/Valve/Steam/apps/<id>, but the casing of the path segments has varied.
    private static VdfBlock? FindApp(VdfBlock block, string appId)
    {
        if (block.Block("apps")?.Block(appId) is { } app) return app;

        foreach (var child in block.Values.OfType<VdfBlock>())
            if (FindApp(child, appId) is { } found)
                return found;

        return null;
    }
}
