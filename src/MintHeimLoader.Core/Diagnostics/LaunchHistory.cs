using System.Text.Json;
using System.Text.Json.Serialization;

namespace MintHeimLoader.Core.Diagnostics;

public enum LaunchOutcome
{
    /// <summary>The game is running and hasn't had time to finish loading.</summary>
    Running,

    /// <summary>BepInEx loaded and the game reached the main menu.</summary>
    ReachedMenu,

    /// <summary>BepInEx started but the game never got to the main menu: it hung, or was closed while loading.</summary>
    Stalled,

    /// <summary>BepInEx hit a fatal error or never finished starting.</summary>
    Failed,
}

/// <param name="Profile">The profile that was active for the launch.</param>
/// <param name="Plugins">Names of the plugins BepInEx loaded, without versions.</param>
public sealed record LaunchRecord(
    string Profile,
    DateTimeOffset Started,
    string? BepInExVersion,
    List<string> Plugins,
    LaunchOutcome Outcome,
    int ProblemCount);

/// <summary>
/// BepInEx overwrites its log on every launch, so a mod that hung the game one night is forgotten by the
/// next. This keeps one line per launch so the same mod showing up in every bad launch stands out.
/// </summary>
public static class LaunchHistory
{
    /// <summary>A running game whose log hasn't moved for this long is treated as stuck.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(45);

    public static LaunchOutcome Classify(LaunchLog log, bool gameRunning, DateTimeOffset now)
    {
        if (log.FatalError) return LaunchOutcome.Failed;
        if (log.ReachedMenu) return LaunchOutcome.ReachedMenu;

        if (gameRunning && now - log.Modified < StuckAfter) return LaunchOutcome.Running;

        // BepInEx got going (it started, finished, or loaded something) yet the menu never came.
        return log.ChainloaderFinished || log.Plugins.Count > 0 ? LaunchOutcome.Stalled : LaunchOutcome.Failed;
    }

    public static LaunchRecord ToRecord(string profile, LaunchLog log, LaunchOutcome outcome) => new(
        profile,
        log.Started ?? log.Modified,
        log.BepInExVersion,
        log.Plugins.Select(p => p.Name).ToList(),
        outcome,
        log.Problems.Count);

    /// <summary>
    /// Plugins in <paramref name="record"/> that have never been part of a launch that reached the main menu.
    /// Empty when nothing has ever worked, since then there is no baseline to compare against.
    /// </summary>
    public static IReadOnlyList<string> Suspects(IEnumerable<LaunchRecord> history, LaunchRecord record)
    {
        var worked = history.Where(r => r.Outcome == LaunchOutcome.ReachedMenu).ToList();
        if (worked.Count == 0) return [];

        var known = worked.SelectMany(r => r.Plugins).Select(BepInExLog.Normalize).ToHashSet();
        return record.Plugins.Where(p => !known.Contains(BepInExLog.Normalize(p))).Distinct().ToList();
    }
}

public sealed class LaunchHistoryStore(string path)
{
    private const int MaxRecords = 40;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>Forgets every remembered launch. Returns how many there were.</summary>
    public int Clear()
    {
        var count = Load().Count;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }

        return count;
    }

    public List<LaunchRecord> Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<List<LaunchRecord>>(File.ReadAllText(path), Json) ?? []
                : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return []; // a damaged history is only a convenience; start over
        }
    }

    /// <summary>
    /// Merges launches into the saved history, one entry per profile and start time, newest first.
    /// Launches that are still running aren't saved because their outcome isn't known yet.
    /// </summary>
    public List<LaunchRecord> Add(IEnumerable<LaunchRecord> launches)
    {
        var all = Load();
        var changed = false;

        foreach (var launch in launches.Where(l => l.Outcome != LaunchOutcome.Running))
        {
            var index = all.FindIndex(r =>
                r.Profile.Equals(launch.Profile, StringComparison.OrdinalIgnoreCase) && r.Started == launch.Started);

            if (index < 0) { all.Add(launch); changed = true; }
            else if (!SameLaunch(all[index], launch)) { all[index] = launch; changed = true; }
        }

        all = all.OrderByDescending(r => r.Started).Take(MaxRecords).ToList();
        if (changed) Save(all);
        return all;
    }

    private static bool SameLaunch(LaunchRecord a, LaunchRecord b) =>
        a.Outcome == b.Outcome && a.ProblemCount == b.ProblemCount && a.Plugins.SequenceEqual(b.Plugins);

    private void Save(List<LaunchRecord> records)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(records, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember history shouldn't break the checks.
        }
    }
}
