namespace MintHeimLoader.Core;

public static class AppPaths
{
    /// <summary>Follows the XDG spec: <c>$XDG_DATA_HOME/MintHeimLoader</c>, else <c>~/.local/share/MintHeimLoader</c>.</summary>
    public static string DataRoot
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var baseDir = !string.IsNullOrWhiteSpace(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            return Path.Combine(baseDir, "MintHeimLoader");
        }
    }

    public static string CacheDirectory => Path.Combine(DataRoot, "cache");
    public static string DownloadsDirectory => Path.Combine(CacheDirectory, "downloads");
}
