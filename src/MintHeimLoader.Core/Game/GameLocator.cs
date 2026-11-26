using System.Text.RegularExpressions;

namespace MintHeimLoader.Core.Game;

/// <summary>Finds the Steam install of Valheim (app 892970) across library folders.</summary>
public static partial class GameLocator
{
    public const string SteamAppId = "892970";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPath();

    /// <summary>Steam roots to try: native, the ~/.steam symlinks (which may point anywhere), Flatpak.</summary>
    public static IEnumerable<string> SteamRoots(string home)
    {
        yield return Path.Combine(home, ".local/share/Steam");
        yield return Path.Combine(home, ".steam/steam");
        yield return Path.Combine(home, ".steam/root");
        yield return Path.Combine(home, ".steam/debian-installation");
        yield return Path.Combine(home, ".var/app/com.valvesoftware.Steam/.local/share/Steam");
    }

    public static string? FindValheim(string? home = null, IEnumerable<string>? steamRoots = null)
    {
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        foreach (var root in steamRoots ?? SteamRoots(home))
        {
            foreach (var library in Libraries(root))
            {
                var game = Path.Combine(library, "steamapps", "common", "Valheim");
                var manifest = Path.Combine(library, "steamapps", $"appmanifest_{SteamAppId}.acf");
                if (File.Exists(Path.Combine(game, "valheim.exe")) || (Directory.Exists(game) && File.Exists(manifest)))
                    return game;
            }
        }

        return null;
    }

    /// <summary>Where the game folder came from.</summary>
    public enum Source { Automatic, ChosenByUser }

    /// <param name="Path">The Valheim folder.</param>
    public sealed record Location(string Path, Source Source);

    /// <summary>
    /// The Valheim folder to use: the one the user chose if it still looks right, otherwise whatever
    /// <paramref name="autoDetect"/> finds (null if neither works).
    /// </summary>
    public static Location? Resolve(string? chosen, Func<string?> autoDetect)
    {
        if (!string.IsNullOrWhiteSpace(chosen) && LooksLikeValheim(chosen)) return new Location(chosen, Source.ChosenByUser);

        return autoDetect() is { } found ? new Location(found, Source.Automatic) : null;
    }

    /// <summary>A folder that holds the game: its executable (native or Windows build) or its data folder.</summary>
    public static bool LooksLikeValheim(string folder) =>
        Directory.Exists(folder)
        && (File.Exists(Path.Combine(folder, "valheim.x86_64"))
            || File.Exists(Path.Combine(folder, "valheim.exe"))
            || Directory.Exists(Path.Combine(folder, "valheim_Data")));

    /// <summary>
    /// The Valheim folder for whatever the user picked, being forgiving about how close they got: the folder
    /// itself, a folder containing <c>Valheim</c>, or a Steam library root. Null if none of those hold the game.
    /// </summary>
    public static string? FromChoice(string picked)
    {
        if (string.IsNullOrWhiteSpace(picked)) return null;

        string[] candidates =
        [
            picked,
            Path.Combine(picked, "Valheim"),
            Path.Combine(picked, "common", "Valheim"),
            Path.Combine(picked, "steamapps", "common", "Valheim"),
        ];

        return candidates.Select(c => Path.GetFullPath(c)).FirstOrDefault(LooksLikeValheim);
    }

    private static IEnumerable<string> Libraries(string steamRoot)
    {
        if (!Directory.Exists(steamRoot)) yield break;

        yield return steamRoot;

        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) yield break;

        foreach (Match m in LibraryPath().Matches(File.ReadAllText(vdf)))
            yield return m.Groups[1].Value.Replace(@"\\", @"\");
    }

    /// <summary>
    /// Whether a <c>/proc/&lt;pid&gt;/cmdline</c> (NUL-separated) is the game itself: the native <c>valheim.x86_64</c> or
    /// the Windows <c>valheim.exe</c> under Wine. Compares whole file names, so a shell that merely mentions
    /// the name in a longer argument doesn't count.
    /// </summary>
    public static bool RunsValheim(string cmdline) =>
        cmdline.Split('\0').Any(arg =>
        {
            var name = arg[(arg.LastIndexOfAny(['/', '\\']) + 1)..];
            return name.Equals("valheim.x86_64", StringComparison.OrdinalIgnoreCase)
                   || name.Equals("valheim.exe", StringComparison.OrdinalIgnoreCase);
        });

    private static bool IsGameExecutable(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.Equals("valheim.x86_64", StringComparison.OrdinalIgnoreCase)
               || name.Equals("valheim.exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The game process itself, as opposed to Steam's wrappers that merely carry its path as an argument:
    /// the one whose own executable (argv[0]) is Valheim.
    /// </summary>
    public static int? FindGameProcess(string procRoot = "/proc")
    {
        if (!Directory.Exists(procRoot)) return null;

        foreach (var dir in Directory.EnumerateDirectories(procRoot))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var pid)) continue;
            try
            {
                var argv0 = File.ReadAllText(Path.Combine(dir, "cmdline")).Split('\0')[0];
                if (IsGameExecutable(argv0)) return pid;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        return null;
    }

    /// <summary>Valheim's own log folder for the native build (the Windows build keeps it inside its Wine prefix).</summary>
    public static string PlayerLogDirectory(string home)
    {
        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config)) config = Path.Combine(home, ".config");
        return Path.Combine(config, "unity3d", "IronGate", "Valheim");
    }

    /// <summary>True if a Valheim process is running; swapping profiles underneath it would be unsafe.</summary>
    public static bool IsRunning()
    {
        if (!Directory.Exists("/proc")) return false;

        foreach (var dir in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(dir), out _)) continue;
            try
            {
                var cmd = File.ReadAllText(Path.Combine(dir, "cmdline"));
                if (RunsValheim(cmd)) return true;
            }
            catch (IOException) { } // process exited while we were looking
            catch (UnauthorizedAccessException) { }
        }

        return false;
    }
}
