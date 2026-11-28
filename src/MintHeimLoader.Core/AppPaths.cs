namespace MintHeimLoader.Core;

public static class AppPaths
{
    /// <summary>
    /// An empty file with this name next to the program switches on portable mode: everything the app stores
    /// (profiles, downloads, logs) goes into a <c>data</c> folder beside it, so the whole folder can be copied
    /// or deleted as one and nothing is written to the user's home folder.
    /// </summary>
    public const string PortableMarker = "portable.txt";

    /// <summary>True when the program is running in portable mode.</summary>
    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, PortableMarker));

    public static string DataRoot => ResolveDataRoot(
        AppContext.BaseDirectory,
        Environment.GetEnvironmentVariable("XDG_DATA_HOME"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        OperatingSystem.IsWindows() ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : null);

    /// <summary>
    /// Portable mode (a marker file in <paramref name="baseDirectory"/>) keeps data in <c>&lt;baseDirectory&gt;/data</c>.
    /// On Windows (<paramref name="windowsLocalAppData"/> is given) it is <c>%LOCALAPPDATA%\MintHeimLoader</c>.
    /// Otherwise it follows the XDG spec: <c>$XDG_DATA_HOME/MintHeimLoader</c>, else <c>~/.local/share/MintHeimLoader</c>.
    /// </summary>
    public static string ResolveDataRoot(string baseDirectory, string? xdgDataHome, string userProfile, string? windowsLocalAppData = null)
    {
        if (File.Exists(Path.Combine(baseDirectory, PortableMarker)))
            return Path.Combine(baseDirectory, "data");

        if (!string.IsNullOrWhiteSpace(windowsLocalAppData))
            return Path.Combine(windowsLocalAppData, "MintHeimLoader");

        var baseDir = !string.IsNullOrWhiteSpace(xdgDataHome)
            ? xdgDataHome
            : Path.Combine(userProfile, ".local", "share");
        return Path.Combine(baseDir, "MintHeimLoader");
    }

    public static string CacheDirectory => Path.Combine(DataRoot, "cache");
    public static string DownloadsDirectory => Path.Combine(CacheDirectory, "downloads");
}
