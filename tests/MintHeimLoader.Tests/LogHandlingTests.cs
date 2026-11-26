using MintHeimLoader.App.ViewModels;
using MintHeimLoader.Core;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public class LogHandlingTests
{
    private static string Overlay(ProfileStore store, string name, params string[] parts) =>
        System.IO.Path.Combine([store.OverlayPath(name), .. parts]);

    private static void Write(string path, string text = "x")
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>A profile that has been launched: a mod, a setting, BepInEx's log and its rebuildable cache.</summary>
    private static ProfileManifest Launched(ProfileStore store, string name)
    {
        var profile = store.Create(name);
        Write(Overlay(store, name, "BepInEx", "plugins", "Owner-Mod", "Mod.dll"), "dll");
        Write(Overlay(store, name, "BepInEx", "config", "owner.mod.cfg"), "Speed = 9");
        Write(Overlay(store, name, "BepInEx", "LogOutput.log"), "[Info] launched");
        Write(Overlay(store, name, "BepInEx", "cache", "chainloader_typeloader.dat"), "cache");
        return profile;
    }

    [Theory]
    [InlineData("LogOutput.log", true)]
    [InlineData("logoutput.LOG", true)]
    [InlineData("error.log", true)]
    [InlineData("LogOutput.log.1", true)]
    [InlineData("output_log.txt", true)]
    [InlineData("LogOutput.txt", true)]
    [InlineData("sub/dir/mod.log", true)]
    [InlineData("owner.mod.cfg", false)]
    [InlineData("Logging.cfg", false)]    // a real setting that merely mentions logging
    [InlineData("catalog.json", false)]
    [InlineData("dialog.yml", false)]
    public void IsLogFileRecognisesLogsButNotSettings(string name, bool expected) =>
        Assert.Equal(expected, ProfileStore.IsLogFile(name));

    [Fact]
    public void ExportLeavesLogsOutEvenWhenTheyHaveASettingsLookingName()
    {
        using var dir = new TempDir();
        var store = new ProfileStore(dir.Path);
        var profile = Launched(store, "Source");
        Write(Overlay(store, "Source", "BepInEx", "config", "output_log.txt"), "noise");
        Write(Overlay(store, "Source", "BepInEx", "config", "mod.log"), "noise");
        Write(Overlay(store, "Source", "BepInEx", "config", "Logging.cfg"), "Level = 1");
        var file = System.IO.Path.Combine(dir.Path, "out" + ProfileArchiveFile.Extension);

        var summary = ProfileArchiveFile.Export(store, profile, file);

        Assert.Equal(["Logging.cfg", "owner.mod.cfg"], ProfileArchiveFile.Read(file).ConfigFiles.Order());
        Assert.Equal(2, summary.SkippedFiles);
    }

    [Fact]
    public void ImportIgnoresLogsPackedByOtherToolsInsteadOfRefusingTheFile()
    {
        using var dir = new TempDir();
        var file = dir.Zip("other" + ProfileArchiveFile.Extension,
            ("mintheimloader-profile.json", """{"Format":1,"Name":"Theirs","Mods":[]}"""),
            ("config/owner.mod.cfg", "Speed = 9"),
            ("config/LogOutput.log", "[Info] their launch"),
            ("config/output_log.txt", "their unity log"));

        var archive = ProfileArchiveFile.Read(file);

        Assert.Equal(["owner.mod.cfg"], archive.ConfigFiles);
    }

    [Fact]
    public void ACopiedProfileStartsWithoutTheOriginalsLogOrCache()
    {
        using var dir = new TempDir();
        var store = new ProfileStore(dir.Path);
        Launched(store, "Original");

        store.Clone("Original", "Copy");

        Assert.False(File.Exists(store.LogPath("Copy")));
        Assert.False(Directory.Exists(Overlay(store, "Copy", "BepInEx", "cache")));
        Assert.True(File.Exists(Overlay(store, "Copy", "BepInEx", "plugins", "Owner-Mod", "Mod.dll")));
        Assert.Equal("Speed = 9", File.ReadAllText(Overlay(store, "Copy", "BepInEx", "config", "owner.mod.cfg")));
        Assert.True(File.Exists(store.LogPath("Original")), "the original keeps its own log");
    }

    [Fact]
    public void ClearLogsRemovesEveryProfilesLogAndNothingElse()
    {
        using var dir = new TempDir();
        var store = new ProfileStore(dir.Path);
        Launched(store, "A");
        Launched(store, "B");
        store.Create("NeverLaunched");

        Assert.Equal(2, store.ClearLogs());

        Assert.False(File.Exists(store.LogPath("A")));
        Assert.False(File.Exists(store.LogPath("B")));
        Assert.True(File.Exists(Overlay(store, "A", "BepInEx", "plugins", "Owner-Mod", "Mod.dll")));
        Assert.True(File.Exists(Overlay(store, "B", "BepInEx", "config", "owner.mod.cfg")));
        Assert.Equal(0, store.ClearLogs());
    }

    [Fact]
    public void LaunchHistoryClearForgetsEverythingAndCountsWhatWasThere()
    {
        using var dir = new TempDir();
        var history = new LaunchHistoryStore(System.IO.Path.Combine(dir.Path, "launch-history.json"));
        var when = DateTimeOffset.UtcNow;
        history.Add([
            new LaunchRecord("A", when, null, [], LaunchOutcome.ReachedMenu, 0),
            new LaunchRecord("B", when.AddMinutes(-5), null, [], LaunchOutcome.Stalled, 0),
        ]);

        Assert.Equal(2, history.Clear());

        Assert.Empty(history.Load());
        Assert.Equal(0, history.Clear());
    }

    [Fact]
    public void HangReportsCanBeListedAndCleared()
    {
        using var dir = new TempDir();
        File.WriteAllText(System.IO.Path.Combine(dir.Path, "hang-20261124-180000-A.txt"), "r1");
        File.WriteAllText(System.IO.Path.Combine(dir.Path, "hang-20261125-180000-A.txt"), "r2");
        File.WriteAllText(System.IO.Path.Combine(dir.Path, "notes.txt"), "mine");

        Assert.Equal(2, HangReports.All(dir.Path).Count);
        Assert.EndsWith("20261125-180000-A.txt", HangReports.All(dir.Path)[0]);
        Assert.Equal(2, HangReports.Clear(dir.Path));

        Assert.Empty(HangReports.All(dir.Path));
        Assert.True(File.Exists(System.IO.Path.Combine(dir.Path, "notes.txt")));
        Assert.Empty(HangReports.All(System.IO.Path.Combine(dir.Path, "missing")));
    }
}

public class SetupLogsViewModelTests
{
    [Fact]
    public void ShowLogsSummarisesWhatIsStored()
    {
        var vm = new SetupViewModel(() => { });

        vm.ShowLogs(5, 2, 1);
        Assert.Equal("5 launches remembered, 2 BepInEx logs, 1 hang report", vm.LogsSummary);
        Assert.True(vm.HasLogsToClear);

        vm.ShowLogs(1, 0, 0);
        Assert.Equal("1 launch remembered", vm.LogsSummary);

        vm.ShowLogs(0, 0, 0);
        Assert.Equal("nothing stored", vm.LogsSummary);
        Assert.False(vm.HasLogsToClear);
    }

    [Fact]
    public void ClearingNeedsASecondClick()
    {
        var cleared = 0;
        var vm = new SetupViewModel(() => { }, clearLogs: () => cleared++);
        vm.ShowLogs(3, 1, 0);

        Assert.Equal("Clear…", vm.ClearLogsLabel);
        vm.ClearLogsCommand.Execute(null);
        Assert.Equal(0, cleared);
        Assert.Equal("Click again to clear", vm.ClearLogsLabel);

        vm.ClearLogsCommand.Execute(null);
        Assert.Equal(1, cleared);
        Assert.Equal("Clear…", vm.ClearLogsLabel);
    }

    [Fact]
    public void WithNothingStoredClearingDoesNothing()
    {
        var cleared = 0;
        var vm = new SetupViewModel(() => { }, clearLogs: () => cleared++);
        vm.ShowLogs(0, 0, 0);

        vm.ClearLogsCommand.Execute(null);
        vm.ClearLogsCommand.Execute(null);

        Assert.Equal(0, cleared);
    }

    [Fact]
    public void EmptyingTheStoreDisarmsAPendingConfirmation()
    {
        var vm = new SetupViewModel(() => { }, clearLogs: () => { });
        vm.ShowLogs(2, 0, 0);
        vm.ClearLogsCommand.Execute(null);
        Assert.True(vm.ConfirmingClear);

        vm.ShowLogs(0, 0, 0);

        Assert.False(vm.ConfirmingClear);
    }
}

[Collection("DataRoot")]
public class ClearLogsFlowTests
{
    [Fact]
    public void ClearingRemovesLogsHistoryAndReportsAndTheyStayGone()
    {
        using var dir = new TempDir();
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);
        try
        {
            var store = new ProfileStore(AppPaths.DataRoot);
            var profile = store.Create("Modded");
            Write(store.OverlayPath("Modded") + "/BepInEx/plugins/Owner-Mod/Mod.dll");
            Write(store.OverlayPath("Modded") + "/BepInEx/config/owner.mod.cfg");
            Write(store.LogPath("Modded"), "[Message:   BepInEx] BepInEx 5.4.2200 - valheim (1/1/2026)\n" +
                                           "[Info   :   BepInEx] Loading [Mod 1.0.0] (owner.mod)\n" +
                                           "[Message:   BepInEx] Chainloader startup complete\n");
            var reports = System.IO.Path.Combine(AppPaths.DataRoot, "hang-reports");
            Write(System.IO.Path.Combine(reports, "hang-20261124-180000-Modded.txt"));

            var vm = new MainViewModel(autoDetectGame: () => null);
            vm.Profiles.Add("Modded");
            vm.SelectedProfileName = "Modded";
            vm.RefreshSetup();
            Assert.NotEmpty(vm.Setup.History); // the launch is remembered
            Assert.Contains("1 BepInEx log", vm.Setup.LogsSummary);

            vm.Setup.ClearLogsCommand.Execute(null); // arms
            vm.Setup.ClearLogsCommand.Execute(null); // clears

            Assert.False(File.Exists(store.LogPath("Modded")));
            Assert.Empty(HangReports.All(reports));
            Assert.Empty(vm.Setup.History);
            Assert.False(vm.Setup.HasLogsToClear);
            Assert.Equal("nothing stored", vm.Setup.LogsSummary);
            Assert.Contains("Cleared", vm.Setup.LogsMessage);
            Assert.Contains("untouched", vm.Setup.LogsMessage);
            Assert.True(File.Exists(store.OverlayPath("Modded") + "/BepInEx/plugins/Owner-Mod/Mod.dll"));
            Assert.True(File.Exists(store.OverlayPath("Modded") + "/BepInEx/config/owner.mod.cfg"));

            // The history is rebuilt from logs on every refresh, so it must not come back.
            vm.RefreshSetup();
            Assert.Empty(vm.Setup.History);
            Assert.NotNull(profile);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
        }
    }

    private static void Write(string path, string text = "x")
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
