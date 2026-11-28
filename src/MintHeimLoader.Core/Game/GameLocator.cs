using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MintHeimLoader.Core.Game;

/// <summary>Finds the Steam install of Valheim (app 892970) across library folders.</summary>
public static partial class GameLocator
{
    public const string SteamAppId = "892970";

    /// <summary>The game's executable on this system, which is what to look for when asking the user for the folder.</summary>
    public static string ExecutableName => OperatingSystem.IsWindows() ? "valheim.exe" : "valheim.x86_64";

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPath();

    /// <summary>
    /// Steam roots to try. On Windows: where the registry says Steam lives, then the default install folders.
    /// On Linux: native, the ~/.steam symlinks (which may point anywhere), Flatpak.
    /// </summary>
    public static IEnumerable<string> SteamRoots(string home)
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in WindowsSteamRoots()) yield return root;
            yield break;
        }

        yield return Path.Combine(home, ".local/share/Steam");
        yield return Path.Combine(home, ".steam/steam");
        yield return Path.Combine(home, ".steam/root");
        yield return Path.Combine(home, ".steam/debian-installation");
        yield return Path.Combine(home, ".var/app/com.valvesoftware.Steam/.local/share/Steam");
    }

    /// <summary>
    /// Candidate Steam folders on Windows, best first and without repeats: the registry values (which use forward
    /// slashes and any drive), then the default <c>Program Files</c> locations.
    /// </summary>
    public static IEnumerable<string> WindowsSteamRootCandidates(
        IEnumerable<string?> registryValues, string? programFilesX86, string? programFiles)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        IEnumerable<string?> all = registryValues.Concat(
        [
            programFilesX86 is null ? null : Path.Combine(programFilesX86, "Steam"),
            programFiles is null ? null : Path.Combine(programFiles, "Steam"),
        ]);

        foreach (var value in all)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            var root = value.Replace('/', '\\').TrimEnd('\\');
            if (seen.Add(root)) yield return root;
        }
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<string> WindowsSteamRoots() => WindowsSteamRootCandidates(
        [
            ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            ReadRegistry(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath"),
        ],
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

    [SupportedOSPlatform("windows")]
    private static string? ReadRegistry(RegistryKey hive, string subKey, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(subKey);
            return key?.GetValue(name) as string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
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

    /// <summary>The process id of the running game, on whichever system we are on, or null.</summary>
    public static int? FindRunningGame()
    {
        if (!OperatingSystem.IsWindows()) return FindGameProcess();

        // Windows names a process without its extension; the dedicated server is "valheim_server", a different name.
        var games = Process.GetProcessesByName("valheim");
        try { return games.Length > 0 ? games[0].Id : null; }
        finally { foreach (var p in games) p.Dispose(); }
    }

    /// <summary>
    /// Valheim's own log folder: <c>%USERPROFILE%\AppData\LocalLow\IronGate\Valheim</c> on Windows, and
    /// <c>~/.config/unity3d/IronGate/Valheim</c> for the native Linux build (the Windows build under Proton keeps it
    /// inside its Wine prefix).
    /// </summary>
    public static string PlayerLogDirectory(string home)
    {
        if (OperatingSystem.IsWindows()) return Path.Combine(home, "AppData", "LocalLow", "IronGate", "Valheim");

        var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(config)) config = Path.Combine(home, ".config");
        return Path.Combine(config, "unity3d", "IronGate", "Valheim");
    }

    /// <summary>True if a Valheim process is running; swapping profiles underneath it would be unsafe.</summary>
    public static bool IsRunning()
    {
        if (OperatingSystem.IsWindows()) return FindRunningGame() is not null;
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
