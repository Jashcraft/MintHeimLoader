namespace MintHeimLoader.Core;

public static class PathUtil
{
    /// <summary>
    /// Whether two paths name the same place, ignoring a trailing separator. Windows paths are not case
    /// sensitive, so they compare that way there.
    /// </summary>
    public static bool Same(string a, string b) => string.Equals(
        Path.GetFullPath(a).TrimEnd('/', '\\'),
        Path.GetFullPath(b).TrimEnd('/', '\\'),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
