using MintHeimLoader.App.ViewModels;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Game;

namespace MintHeimLoader.Tests;

public class HangDiagnosticsTests
{
    // Fields after the name: state, then 10 unrelated numbers, then utime and stime.
    private static string Stat(int tid, string name, char state, long user, long system) =>
        $"{tid} ({name}) {state} 1 1 1 0 -1 4194304 100 0 0 0 {user} {system} 0 0 20 0 1 0 12345 1000000 500";

    private static void WriteThread(string proc, int pid, int tid, string name, char state, long user, long system, string? wchan = null)
    {
        var dir = System.IO.Path.Combine(proc, pid.ToString(), "task", tid.ToString());
        Directory.CreateDirectory(dir);
        File.WriteAllText(System.IO.Path.Combine(dir, "stat"), Stat(tid, name, state, user, system));
        if (wchan is not null) File.WriteAllText(System.IO.Path.Combine(dir, "wchan"), wchan);
    }

    [Fact]
    public void ParsesAStatLineWithAnAwkwardThreadName()
    {
        var parsed = HangDiagnostics.ParseStat(Stat(7, "Job.Worker (0) x", 'S', 150, 50));

        Assert.Equal(("Job.Worker (0) x", 'S', 200L), parsed);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("7 (short) S 1 2 3")]
    public void RejectsStatLinesItCannotRead(string stat) => Assert.Null(HangDiagnostics.ParseStat(stat));

    [Fact]
    public void ComparesTwoReadingsIntoPercentOfACore()
    {
        ThreadReading[] before = [new(1, "main", 'R', 1000, null), new(2, "idle", 'S', 500, null), new(3, "gone", 'S', 1, null)];
        ThreadReading[] after = [new(1, "main", 'R', 1090, null), new(2, "idle", 'S', 500, "futex_wait"), new(4, "new", 'R', 10, null)];

        var samples = HangDiagnostics.Compare(before, after, TimeSpan.FromSeconds(1));

        Assert.Equal(["main", "idle"], samples.Select(s => s.Name)); // threads in only one reading are skipped
        Assert.Equal(90, samples[0].CpuPercent, 1);
        Assert.Equal(0, samples[1].CpuPercent, 1);
        Assert.Equal("futex_wait", samples[1].WaitingIn);
    }

    [Fact]
    public void ReadsThreadsFromAProcTree()
    {
        using var dir = new TempDir();
        WriteThread(dir.Path, 42, 42, "valheim.x86_64", 'R', 100, 20, wchan: "0");
        WriteThread(dir.Path, 42, 43, "UnityGfxDevice", 'S', 3, 1, wchan: "futex_wait_queue");

        var threads = HangDiagnostics.ReadThreads(42, dir.Path).OrderBy(t => t.Id).ToList();

        Assert.Equal(2, threads.Count);
        Assert.Equal(120, threads[0].CpuTicks);
        Assert.Null(threads[0].WaitingIn); // "0" means the kernel isn't reporting one
        Assert.Equal("futex_wait_queue", threads[1].WaitingIn);
        Assert.Empty(HangDiagnostics.ReadThreads(999, dir.Path));
    }

    [Fact]
    public async Task SamplingAnIdleTreeIsReportedAsIdle()
    {
        using var dir = new TempDir();
        WriteThread(dir.Path, 42, 42, "valheim.x86_64", 'S', 100, 20);

        var (threads, _) = await HangDiagnostics.SampleAsync(42, TimeSpan.FromMilliseconds(50), dir.Path);

        Assert.StartsWith("Idle", HangDiagnostics.Verdict(threads));
    }

    [Fact]
    public void VerdictDistinguishesSpinningIdleAndBusy()
    {
        ThreadSample T(string name, double cpu) => new(1, name, 'R', cpu, null);

        Assert.StartsWith("Spinning: thread \"Mono\"", HangDiagnostics.Verdict([T("Mono", 99), T("b", 1)]));
        Assert.StartsWith("Idle", HangDiagnostics.Verdict([T("a", 4), T("b", 3)]));
        Assert.StartsWith("Busy but not stuck", HangDiagnostics.Verdict([T("a", 50), T("b", 40), T("c", 30)]));
        Assert.Contains("no readable threads", HangDiagnostics.Verdict([]));
    }

    [Fact]
    public void FindsTheGameProcessButNotTheWrapperThatCarriesItsPath()
    {
        using var dir = new TempDir();
        void Proc(int pid, string cmdline)
        {
            Directory.CreateDirectory(System.IO.Path.Combine(dir.Path, pid.ToString()));
            File.WriteAllText(System.IO.Path.Combine(dir.Path, pid.ToString(), "cmdline"), cmdline);
        }

        Proc(10, "/bin/bash\0-c\0echo /g/Valheim/valheim.x86_64");
        Proc(11, "reaper\0SteamLaunch\0--\0/g/Valheim/valheim.x86_64");
        Proc(12, "/media/x/Valheim/valheim.x86_64\0-logFile\0y");
        Directory.CreateDirectory(System.IO.Path.Combine(dir.Path, "self")); // not a pid

        Assert.Equal(12, GameLocator.FindGameProcess(dir.Path));
        Assert.Null(GameLocator.FindGameProcess(System.IO.Path.Combine(dir.Path, "missing")));
    }

    [Fact]
    public void TailKeepsTheLastLinesAndHidesTheSteamName()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "Player.log");
        File.WriteAllLines(path, Enumerable.Range(1, 10).Select(i => i == 3 ? "Steam initialized, persona:Some Name" : $"line {i}"));

        Assert.Equal(["line 9", "line 10"], HangDiagnostics.Tail(path, 2));
        Assert.Contains("persona:<hidden>", HangDiagnostics.Tail(path, 10)[2]);
        Assert.DoesNotContain("Some Name", string.Join("\n", HangDiagnostics.Tail(path, 10)));
        Assert.Empty(HangDiagnostics.Tail(System.IO.Path.Combine(dir.Path, "none.log"), 5));
    }

    private static HangSnapshot Snapshot(DateTimeOffset taken, string profile = "Modded") => new(
        taken, profile, 42, TimeSpan.FromSeconds(2),
        [new ThreadSample(1, "valheim.x86_64", 'R', 98, null), new ThreadSample(2, "UnityGfx", 'S', 0, "futex_wait")],
        "Spinning: thread \"valheim.x86_64\" is using 98% of a core.",
        ["PlantEverything 1.21.4"], ["Loading: Done"], ["Chainloader startup complete"]);

    [Fact]
    public void ReportReadsAsPlainTextWithTheVerdictFirst()
    {
        var text = HangDiagnostics.Render(Snapshot(new DateTimeOffset(2026, 11, 24, 18, 33, 0, TimeSpan.Zero)));

        var lines = text.Split('\n');
        Assert.StartsWith("Verdict: Spinning", lines[1]);
        Assert.Contains("PlantEverything 1.21.4", text);
        Assert.Contains("98%", text);
        Assert.Contains("waiting in futex_wait", text);
        Assert.Contains("Last lines of Valheim's Player.log", text);
    }

    [Fact]
    public void SavesReportsFindsTheLatestAndPrunesOldOnes()
    {
        using var dir = new TempDir();
        var start = new DateTimeOffset(2026, 11, 24, 18, 0, 0, TimeSpan.Zero);

        string? last = null;
        for (var i = 0; i < 25; i++) last = HangReports.Save(dir.Path, Snapshot(start.AddMinutes(i), "My profile!"));

        Assert.Equal(20, Directory.GetFiles(dir.Path, "hang-*.txt").Length);
        var latest = HangReports.Latest(dir.Path)!;
        Assert.Equal(last, latest.Path);
        Assert.StartsWith("Spinning", latest.Verdict);
        Assert.DoesNotContain("!", System.IO.Path.GetFileName(latest.Path));
        Assert.Null(HangReports.Latest(System.IO.Path.Combine(dir.Path, "nothing")));
    }

    [Fact]
    public void SetupViewModelShowsTheLatestReportAndOnlyOffersCaptureWhileTheGameRuns()
    {
        var vm = new SetupViewModel(() => { });
        Assert.False(vm.ShowHangSection);

        vm.ShowHangReport(new HangReportInfo("/r/hang.txt", DateTimeOffset.UtcNow, "Idle: waiting."));
        Assert.True(vm.ShowHangSection);
        Assert.True(vm.HasHangReport);
        Assert.Contains("Idle: waiting.", vm.HangReportSummary);
        Assert.False(vm.CanCaptureHang);

        vm.GameRunning = true;
        Assert.True(vm.CanCaptureHang);
        vm.Capturing = true;
        Assert.False(vm.CanCaptureHang);

        vm.ShowHangReport(null);
        Assert.False(vm.HasHangReport);
    }

    [Fact]
    public void CaptureCommandCallsBack()
    {
        var called = false;
        var vm = new SetupViewModel(() => { }, null, () => called = true);

        vm.CaptureHangCommand.Execute(null);

        Assert.True(called);
    }
}
