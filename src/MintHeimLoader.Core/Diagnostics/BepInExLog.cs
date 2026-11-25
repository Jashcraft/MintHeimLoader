using System.Globalization;
using System.Text.RegularExpressions;

namespace MintHeimLoader.Core.Diagnostics;

public sealed record LoadedPlugin(string Name, string Version, string? Guid = null);

public sealed record LaunchLog(
    string Path,
    DateTimeOffset Modified,
    string? BepInExVersion,
    string? Game,
    IReadOnlyList<LoadedPlugin> Plugins,
    IReadOnlyList<string> Problems,
    bool ChainloaderFinished,
    bool FatalError,
    bool ReachedMenu = false,
    DateTimeOffset? Started = null);

/// <summary>
/// Reads BepInEx's <c>LogOutput.log</c>, which is the ground truth for what actually loaded: BepInEx
/// rewrites it on every launch, and a mod only appears in it if the game really started it.
/// </summary>
public static partial class BepInExLog
{
    private const int MaxProblems = 30;
    private const int MaxProblemLength = 300;

    // [Info   :   BepInEx] message   /   [Message:   BepInEx] message
    [GeneratedRegex(@"^\[(?<level>\w+)\s*:\s*(?<source>.*?)\s*\] (?<message>.*)$")]
    private static partial Regex Line();

    [GeneratedRegex(@"^BepInEx (?<version>\S+) - (?<game>.+?) \(")]
    private static partial Regex Header();

    // "Loading [Epic Loot 0.15.6] (randyknapp.mods.epicloot)"; older BepInEx omits the trailing GUID.
    [GeneratedRegex(@"^Loading \[(?<name>.+) (?<version>\S+)\](?: \((?<guid>[^)]*)\))?$")]
    private static partial Regex PluginLoading();

    // Valheim's own output, relayed by BepInEx: "11/24/2026 18:28:50: Loading: Done, Total time: 4.1"
    [GeneratedRegex(@"^(?<time>\d\d/\d\d/\d{4} \d\d:\d\d:\d\d): (?<text>.*)$")]
    private static partial Regex GameLine();

    public static LaunchLog? Read(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            // The game may still be running and holding the file open for writing.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd(), path, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static LaunchLog Parse(string text, string path = "", DateTimeOffset modified = default)
    {
        string? version = null, game = null;
        var plugins = new List<LoadedPlugin>();
        var problems = new List<string>();
        var finished = false;
        var fatal = false;
        var reachedMenu = false;
        DateTimeOffset? started = null;

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var match = Line().Match(line);
            if (!match.Success) continue; // stack traces and other continuation lines

            var level = match.Groups["level"].Value;
            var source = match.Groups["source"].Value;
            var message = match.Groups["message"].Value;

            if (version is null && Header().Match(message) is { Success: true } header)
            {
                version = header.Groups["version"].Value;
                game = header.Groups["game"].Value;
            }

            if (PluginLoading().Match(message) is { Success: true } plugin)
                plugins.Add(new LoadedPlugin(plugin.Groups["name"].Value, plugin.Groups["version"].Value,
                    plugin.Groups["guid"].Success ? plugin.Groups["guid"].Value : null));

            if (message.StartsWith("Chainloader startup complete", StringComparison.OrdinalIgnoreCase))
                finished = true;

            if (GameLine().Match(message) is { Success: true } gameLine)
            {
                if (started is null && DateTime.TryParseExact(gameLine.Groups["time"].Value, "MM/dd/yyyy HH:mm:ss",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var local))
                    started = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));

                // Valheim only prints these once the first scene has loaded and the main menu is up.
                var gameText = gameLine.Groups["text"].Value;
                if (gameText.StartsWith("Loading: Done", StringComparison.Ordinal)
                    || gameText.StartsWith("Starting music menu", StringComparison.Ordinal))
                    reachedMenu = true;
            }

            var isFatal = level.Equals("Fatal", StringComparison.OrdinalIgnoreCase);
            var isError = level.Equals("Error", StringComparison.OrdinalIgnoreCase);
            var isLoadWarning = level.Equals("Warning", StringComparison.OrdinalIgnoreCase)
                                && (message.StartsWith("Could not load", StringComparison.OrdinalIgnoreCase)
                                    || message.StartsWith("Skipping", StringComparison.OrdinalIgnoreCase)
                                    || message.Contains("missing the following dependencies", StringComparison.OrdinalIgnoreCase));

            if (isFatal) fatal = true;

            if ((isFatal || isError || isLoadWarning) && problems.Count < MaxProblems)
            {
                var text1 = message.Length > MaxProblemLength ? message[..MaxProblemLength] + "…" : message;
                problems.Add(source.Length > 0 ? $"[{source}] {text1}" : text1);
            }
        }

        return new LaunchLog(path, modified, version, game, plugins, problems, finished, fatal, reachedMenu, started);
    }

    /// <summary>Lower-cased letters and digits only, so "Epic Loot" and "EpicLoot" compare equal.</summary>
    public static string Normalize(string name) =>
        new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// Finds the logged plugin that corresponds to a Thunderstore package name. The two names are chosen by
    /// different people ("Epic Loot" vs "EpicLoot"), so this is a best effort and a miss proves nothing.
    /// </summary>
    public static LoadedPlugin? MatchPackage(LaunchLog log, string packageName)
    {
        var wanted = Normalize(packageName);
        if (wanted.Length == 0) return null;

        return log.Plugins.FirstOrDefault(p => Normalize(p.Name) == wanted)
               ?? log.Plugins.FirstOrDefault(p =>
               {
                   var logged = Normalize(p.Name);
                   return logged.Length >= 4 && wanted.Length >= 4
                          && (logged.Contains(wanted, StringComparison.Ordinal) || wanted.Contains(logged, StringComparison.Ordinal));
               })
               // The GUID is often closer to the package name than the display name is ("randyknapp.mods.epicloot").
               ?? log.Plugins.FirstOrDefault(p => wanted.Length >= 4 && p.Guid is not null
                                                  && Normalize(p.Guid).Contains(wanted, StringComparison.Ordinal));
    }

    public static string FormatTime(DateTimeOffset time) =>
        time.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
