using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MintHeimLoader.Core.Diagnostics;

/// <param name="WaitingIn">The kernel function the thread is sleeping in, when the system reports one.</param>
public sealed record ThreadSample(int Id, string Name, char State, double CpuPercent, string? WaitingIn);

/// <summary>One thread's CPU time (in clock ticks) and state at an instant.</summary>
public sealed record ThreadReading(int Id, string Name, char State, long CpuTicks, string? WaitingIn);

public sealed record HangSnapshot(
    DateTimeOffset Taken,
    string Profile,
    int ProcessId,
    TimeSpan SampledOver,
    IReadOnlyList<ThreadSample> Threads,
    string Verdict,
    IReadOnlyList<string> Plugins,
    IReadOnlyList<string> PlayerLogTail,
    IReadOnlyList<string> BepInExLogTail);

/// <summary>
/// When the game freezes while loading, the useful question is whether it is spinning (an infinite loop in
/// game or mod code) or idle (waiting on a lock, the GPU or the disk). The kernel's per-thread counters
/// answer that without a debugger, so they are sampled twice and compared.
/// </summary>
public static partial class HangDiagnostics
{
    /// <summary>Linux counts CPU time in 1/100 s ticks on every common configuration.</summary>
    public const double TicksPerSecond = 100;

    /// <summary>A thread using this much of one core is considered pinned.</summary>
    public const double PinnedPercent = 80;

    /// <summary>Total CPU below this (percent of one core) means the game is waiting rather than working.</summary>
    public const double IdlePercent = 15;

    [GeneratedRegex(@"persona:\S.*$")]
    private static partial Regex Persona();

    /// <summary>Reads every thread of <paramref name="pid"/> from a <c>/proc</c> tree (injectable for tests).</summary>
    public static List<ThreadReading> ReadThreads(int pid, string procRoot = "/proc")
    {
        var readings = new List<ThreadReading>();
        var tasks = Path.Combine(procRoot, pid.ToString(CultureInfo.InvariantCulture), "task");
        if (!Directory.Exists(tasks)) return readings;

        foreach (var dir in Directory.EnumerateDirectories(tasks))
        {
            if (!int.TryParse(Path.GetFileName(dir), out var tid)) continue;

            try
            {
                if (ParseStat(File.ReadAllText(Path.Combine(dir, "stat"))) is not var (name, state, ticks)) continue;
                readings.Add(new ThreadReading(tid, name, state, ticks, ReadWaiting(dir)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The thread exited between listing and reading.
            }
        }

        return readings;
    }

    private static string? ReadWaiting(string taskDir)
    {
        try
        {
            var wchan = File.ReadAllText(Path.Combine(taskDir, "wchan")).Trim();
            return wchan is "" or "0" ? null : wchan;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Parses <c>/proc/&lt;pid&gt;/task/&lt;tid&gt;/stat</c>. The name sits in parentheses and may itself contain spaces
    /// and parentheses, so the fields are counted from the <em>last</em> closing parenthesis.
    /// </summary>
    public static (string Name, char State, long CpuTicks)? ParseStat(string stat)
    {
        var open = stat.IndexOf('(');
        var close = stat.LastIndexOf(')');
        if (open < 0 || close < open) return null;

        var fields = stat[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // After the name: state is field 3, utime is 14 and stime is 15 (1-based), so indexes 0, 11 and 12 here.
        if (fields.Length < 13 || fields[0].Length != 1) return null;
        if (!long.TryParse(fields[11], out var user) || !long.TryParse(fields[12], out var system)) return null;

        return (stat[(open + 1)..close], fields[0][0], user + system);
    }

    /// <summary>CPU use of each thread present in both readings, as a percentage of one core, busiest first.</summary>
    public static List<ThreadSample> Compare(
        IReadOnlyList<ThreadReading> before, IReadOnlyList<ThreadReading> after, TimeSpan elapsed)
    {
        var seconds = Math.Max(elapsed.TotalSeconds, 0.001);
        var earlier = before.ToDictionary(t => t.Id);

        return after
            .Where(t => earlier.ContainsKey(t.Id))
            .Select(t => new ThreadSample(
                t.Id, t.Name, t.State,
                Math.Max(0, t.CpuTicks - earlier[t.Id].CpuTicks) / TicksPerSecond / seconds * 100,
                t.WaitingIn))
            .OrderByDescending(t => t.CpuPercent)
            .ThenBy(t => t.Id)
            .ToList();
    }

    public static async Task<(List<ThreadSample> Threads, TimeSpan Elapsed)> SampleAsync(
        int pid, TimeSpan interval, string procRoot = "/proc", CancellationToken ct = default)
    {
        var first = ReadThreads(pid, procRoot);
        var started = DateTime.UtcNow;
        await Task.Delay(interval, ct).ConfigureAwait(false);
        var second = ReadThreads(pid, procRoot);
        var elapsed = DateTime.UtcNow - started;

        return (Compare(first, second, elapsed), elapsed);
    }

    /// <summary>A plain-language reading of the samples. It is a heuristic, and says so.</summary>
    public static string Verdict(IReadOnlyList<ThreadSample> threads)
    {
        if (threads.Count == 0) return "The game process had no readable threads; it may have exited.";

        var busiest = threads[0];
        var total = threads.Sum(t => t.CpuPercent);

        if (busiest.CpuPercent >= PinnedPercent)
            return $"Spinning: thread \"{busiest.Name}\" is using {busiest.CpuPercent:0}% of a core. " +
                   "That usually means an infinite loop in game or mod code rather than a deadlock.";

        if (total < IdlePercent)
            return $"Idle: the whole game is using only {total:0}% of one core. " +
                   "It is waiting on something (a lock, the GPU, the disk or the network) rather than computing.";

        return $"Busy but not stuck on one thread: {total:0}% of a core in total, the busiest thread \"{busiest.Name}\" at {busiest.CpuPercent:0}%. " +
               "It may just be loading slowly.";
    }

    public static IReadOnlyList<string> Tail(string path, int lines)
    {
        try
        {
            if (!File.Exists(path)) return [];

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var queue = new Queue<string>();
            while (reader.ReadLine() is { } line)
            {
                queue.Enqueue(Redact(line));
                if (queue.Count > lines) queue.Dequeue();
            }

            return queue.ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Valheim logs your Steam name at startup; reports get shared, so hide it.</summary>
    public static string Redact(string line) => Persona().Replace(line, "persona:<hidden>");

    public static string Render(HangSnapshot s)
    {
        var text = new StringBuilder();
        text.AppendLine("MintHeimLoader hang report");
        text.AppendLine($"Verdict: {s.Verdict}");
        text.AppendLine();
        text.AppendLine($"Taken:   {s.Taken.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"Profile: {s.Profile}");
        text.AppendLine($"Process: {s.ProcessId} (sampled over {s.SampledOver.TotalSeconds:0.0} s)");
        text.AppendLine($"Plugins: {(s.Plugins.Count == 0 ? "none" : string.Join(", ", s.Plugins))}");
        text.AppendLine();
        text.AppendLine("Busiest threads (percent of one core):");
        foreach (var t in s.Threads.Take(10))
            text.AppendLine($"  {t.CpuPercent,5:0}%  {t.State}  {t.Name,-20} {(t.WaitingIn is null ? "" : "waiting in " + t.WaitingIn)}".TrimEnd());
        text.AppendLine($"  ({s.Threads.Count} threads in total)");
        text.AppendLine();
        AppendSection(text, "Last lines of Valheim's Player.log", s.PlayerLogTail);
        AppendSection(text, "Last lines of BepInEx's LogOutput.log", s.BepInExLogTail);
        return text.ToString();
    }

    private static void AppendSection(StringBuilder text, string title, IReadOnlyList<string> lines)
    {
        text.AppendLine($"--- {title} ---");
        if (lines.Count == 0) text.AppendLine("(not available)");
        foreach (var line in lines) text.AppendLine(line);
        text.AppendLine();
    }
}

public sealed record HangReportInfo(string Path, DateTimeOffset Taken, string Verdict);

/// <summary>Saves hang reports as text files the user can read or share, and finds the latest one.</summary>
public static class HangReports
{
    private const int Keep = 20;

    public static string Save(string directory, HangSnapshot snapshot)
    {
        Directory.CreateDirectory(directory);

        var safeProfile = new string(snapshot.Profile.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        var path = Path.Combine(directory, $"hang-{snapshot.Taken.ToLocalTime():yyyyMMdd-HHmmss}-{safeProfile}.txt");
        File.WriteAllText(path, HangDiagnostics.Render(snapshot));

        foreach (var old in Directory.EnumerateFiles(directory, "hang-*.txt").OrderByDescending(f => f).Skip(Keep))
        {
            try { File.Delete(old); } catch (IOException) { }
        }

        return path;
    }

    /// <summary>The saved reports, newest first.</summary>
    public static IReadOnlyList<string> All(string directory) =>
        Directory.Exists(directory)
            ? Directory.EnumerateFiles(directory, "hang-*.txt").OrderByDescending(f => f).ToList()
            : [];

    /// <summary>Deletes every saved report. Returns how many were removed.</summary>
    public static int Clear(string directory)
    {
        var removed = 0;
        foreach (var report in All(directory))
        {
            try
            {
                File.Delete(report);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return removed;
    }

    public static HangReportInfo? Latest(string directory)
    {
        if (!Directory.Exists(directory)) return null;

        var path = Directory.EnumerateFiles(directory, "hang-*.txt").OrderByDescending(f => f).FirstOrDefault();
        if (path is null) return null;

        try
        {
            var verdict = File.ReadLines(path).Skip(1).FirstOrDefault(l => l.StartsWith("Verdict: ", StringComparison.Ordinal));
            return new HangReportInfo(path, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero),
                verdict?["Verdict: ".Length..] ?? "");
        }
        catch (IOException)
        {
            return null;
        }
    }
}
