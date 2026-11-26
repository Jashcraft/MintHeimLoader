using System.Threading;
using MintHeimLoader.App.Services;
using MintHeimLoader.App.ViewModels;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public class ImportProfileViewModelTests
{
    private static ProfileArchive Archive(string name = "Friends pack", int mods = 3) => new(
        name, new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero),
        Enumerable.Range(1, mods).Select(i => new ArchivedMod($"Owner-Mod{i}", "1.0.0", i != 2, false)).ToList(),
        ["a.cfg", "b/c.yml"], 10);

    [Theory]
    [InlineData("", "Give the new profile a name.")]
    [InlineData("   ", "Give the new profile a name.")]
    [InlineData(".hidden", "A name can't start with a dot.")]
    [InlineData("a/b", "A name can't contain / or other special characters.")]
    public void ValidateNameRejectsUnusableNames(string name, string expected) =>
        Assert.Equal(expected, ImportProfileViewModel.ValidateName(name, []));

    [Fact]
    public void ValidateNameRejectsTooLongNames() =>
        Assert.NotNull(ImportProfileViewModel.ValidateName(new string('x', ImportProfileViewModel.MaxNameLength + 1), []));

    [Fact]
    public void ValidateNameRejectsExistingNamesIgnoringCase() =>
        Assert.Contains("already exists", ImportProfileViewModel.ValidateName(" default ", ["Default"]));

    [Fact]
    public void ValidateNameAcceptsOrdinaryNames() =>
        Assert.Null(ImportProfileViewModel.ValidateName("Boss run (2)", ["Default"]));

    [Fact]
    public void SuggestNameUsesTheFilesNameThenNumbersIt()
    {
        Assert.Equal("Friends pack", ImportProfileViewModel.SuggestName("Friends pack", ["Default"]));
        Assert.Equal("Friends pack (2)", ImportProfileViewModel.SuggestName("Friends pack", ["friends pack"]));
        Assert.Equal("Friends pack (3)", ImportProfileViewModel.SuggestName("Friends pack", ["Friends pack", "Friends pack (2)"]));
    }

    [Fact]
    public void SuggestNameCleansUpUnsafeNames()
    {
        Assert.Equal("etcpasswd", ImportProfileViewModel.SuggestName("../etc/passwd", []));
        Assert.Equal("Imported profile", ImportProfileViewModel.SuggestName("///", []));
        Assert.Equal(ImportProfileViewModel.MaxNameLength, ImportProfileViewModel.SuggestName(new string('y', 200), []).Length);
    }

    [Fact]
    public void ADefaultChoiceCreatesANewProfileWithTheSuggestedName()
    {
        var vm = new ImportProfileViewModel(Archive(), ["Default", "Friends pack"], "Default");

        Assert.True(vm.CreateNew);
        Assert.Equal("Friends pack (2)", vm.NewName);
        Assert.True(vm.CanImport);
        Assert.Equal(new ImportChoice(ImportMode.CreateNew, "Friends pack (2)"), vm.TryBuildChoice());
    }

    [Fact]
    public void ANewNameIsTrimmedAndValidatedAsTheUserTypes()
    {
        var vm = new ImportProfileViewModel(Archive(), ["Default"], null);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.NewName = "Default";
        Assert.False(vm.CanImport);
        Assert.True(vm.HasError);
        Assert.Null(vm.TryBuildChoice());
        Assert.Contains(nameof(ImportProfileViewModel.CanImport), changed);

        vm.NewName = "  Fresh  ";
        Assert.True(vm.CanImport);
        Assert.False(vm.HasError);
        Assert.Equal(new ImportChoice(ImportMode.CreateNew, "Fresh"), vm.TryBuildChoice());
    }

    [Fact]
    public void ReplacingChoosesTheSelectedExistingProfileAndWarns()
    {
        var vm = new ImportProfileViewModel(Archive(), ["Default", "Modded"], "Modded");

        vm.ReplaceExisting = true;

        Assert.False(vm.CreateNew);
        Assert.Equal("Modded", vm.SelectedExisting);
        Assert.Contains("'Modded' will be replaced", vm.ReplaceWarning);
        Assert.Equal(new ImportChoice(ImportMode.Replace, "Modded"), vm.TryBuildChoice());

        vm.SelectedExisting = "Default";
        Assert.Contains("'Default'", vm.ReplaceWarning);
        Assert.Equal(new ImportChoice(ImportMode.Replace, "Default"), vm.TryBuildChoice());
    }

    [Fact]
    public void ReplacingIsPossibleEvenWhenTheNewNameIsInvalid()
    {
        var vm = new ImportProfileViewModel(Archive(), ["Default"], "Default");
        vm.NewName = "";
        Assert.False(vm.CanImport);

        vm.ReplaceExisting = true;

        Assert.True(vm.CanImport);
        Assert.False(vm.HasError);
    }

    [Fact]
    public void ReplacingWithNoProfilesToReplaceCannotImport()
    {
        var vm = new ImportProfileViewModel(Archive(), [], null);

        vm.ReplaceExisting = true;

        Assert.False(vm.CanImport);
        Assert.Equal("Pick the profile to replace.", vm.Error);
        Assert.Null(vm.TryBuildChoice());
    }

    [Fact]
    public void ASelectionThatNoLongerExistsFallsBackToTheFirstProfile()
    {
        var vm = new ImportProfileViewModel(Archive(), ["A", "B"], "Gone");

        Assert.Equal("A", vm.SelectedExisting);
    }

    [Fact]
    public void TheSummaryAndModListDescribeTheFile()
    {
        var vm = new ImportProfileViewModel(Archive(), [], null);

        Assert.Equal("Friends pack", vm.ArchiveName);
        Assert.StartsWith("3 mods  ·  2 settings files  ·  exported 2026-11-", vm.Summary);
        Assert.Equal(["Owner-Mod1 1.0.0", "Owner-Mod2 1.0.0  (disabled)", "Owner-Mod3 1.0.0"], vm.Mods.Select(m => m.Text));
    }

    [Fact]
    public void TheSummaryUsesSingularNouns()
    {
        var archive = new ProfileArchive("Solo", default, [new ArchivedMod("A-B", "1.0.0", true, false)], ["a.cfg"], 1);

        Assert.Equal("1 mod  ·  1 settings file", new ImportProfileViewModel(archive, [], null).Summary);
    }
}

public class ImportDialogRunTests
{
    private static ProfileArchive Archive(int mods = 3) => new(
        "Friends pack", default,
        Enumerable.Range(1, mods).Select(i => new ArchivedMod($"Owner-Mod{i}", "1.0.0", true, false)).ToList(), ["a.cfg", "b.cfg"], 10);

    private static ImportProfileViewModel Make(ImportRunner? run, string? selected = "Modded") =>
        new(Archive(), ["Default", "Modded"], selected, run);

    private static ImportResult Done(string name = "Friends pack", int mods = 3, int files = 2, string[]? failed = null, string[]? notes = null) =>
        new(true, name, mods, files, failed ?? [], notes ?? []);

    private static async Task Eventually(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until) await Task.Delay(10);
        Assert.True(condition(), "Timed out waiting for the dialog to update.");
    }

    [Fact]
    public async Task ASuccessfulImportEndsWithAReadyMessage()
    {
        ImportChoice? received = null;
        var vm = Make((choice, _, _) => { received = choice; return Task.FromResult(new ImportAttempt(Done())); });

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal(new ImportChoice(ImportMode.CreateNew, "Friends pack"), received);
        Assert.True(vm.IsFinished);
        Assert.False(vm.IsRunning);
        Assert.False(vm.IsEditing);
        Assert.False(vm.CanImport);
        Assert.Equal("✔", vm.ResultIcon);
        Assert.Equal("'Friends pack' is ready: 3 mods and 2 settings files.", vm.ResultTitle);
        Assert.Contains("click Activate selected profile", Assert.Single(vm.ResultDetails));
        Assert.Equal(1, vm.Progress);
    }

    [Fact]
    public async Task ProgressShowsTheCurrentModItsDownloadAndEachTick()
    {
        var release = new TaskCompletionSource();
        IProgress<ImportProgress>? report = null;
        var vm = Make((_, progress, _) => { report = progress; return release.Task.ContinueWith(_ => new ImportAttempt(Done())); });

        var running = vm.ImportCommand.ExecuteAsync(null);
        await Eventually(() => report is not null);
        Assert.True(vm.IsRunning);
        Assert.False(vm.IsEditing);

        report!.Report(new ImportProgress("Installing Owner-Mod1 (1/3)…", 0.15, 0, ModImportState.Downloading, 0.5));
        await Eventually(() => vm.ProgressText.EndsWith("50%"));
        Assert.Equal("Installing Owner-Mod1 (1/3)… 50%", vm.ProgressText);
        Assert.Equal(0.15, vm.Progress, 3);
        Assert.Equal(ModImportState.Downloading, vm.Mods[0].State);
        Assert.Equal(ModImportState.Waiting, vm.Mods[1].State);

        report.Report(new ImportProgress("Installing Owner-Mod1 (1/3)…", 0.3, 0, ModImportState.Installed));
        await Eventually(() => vm.Mods[0].State == ModImportState.Installed);
        Assert.Equal("✔", vm.Mods[0].Icon);

        // A download report that arrives late can't take the tick away again.
        report.Report(new ImportProgress("Installing Owner-Mod1 (1/3)…", 0.25, 0, ModImportState.Downloading, 0.9));
        report.Report(new ImportProgress("Installing Owner-Mod2 (2/3)…", 0.3, 1, ModImportState.Failed));
        await Eventually(() => vm.Mods[1].State == ModImportState.Failed);
        Assert.Equal(ModImportState.Installed, vm.Mods[0].State);

        release.SetResult();
        await running;
        Assert.True(vm.IsFinished);
    }

    [Fact]
    public async Task ImportingCannotBeStartedTwice()
    {
        var calls = 0;
        var release = new TaskCompletionSource();
        var vm = Make((_, _, _) => { calls++; return release.Task.ContinueWith(_ => new ImportAttempt(Done())); });

        var running = vm.ImportCommand.ExecuteAsync(null);
        Assert.False(vm.CanImport);
        await vm.ImportCommand.ExecuteAsync(null);
        release.SetResult();
        await running;

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CancellingStopsTheImportAndSaysNothingWasCreated()
    {
        var started = new TaskCompletionSource();
        var vm = Make(async (_, _, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return new ImportAttempt(null); });

        var running = vm.ImportCommand.ExecuteAsync(null);
        await started.Task;
        vm.CancelImport();
        await running;

        Assert.True(vm.IsFinished);
        Assert.Equal("!", vm.ResultIcon);
        Assert.Equal("Import cancelled. No profile was created.", vm.ResultTitle);
        Assert.True(vm.Attempt!.Cancelled);
    }

    [Fact]
    public async Task CancellingAReplaceSaysTheProfileWasNotChanged()
    {
        var started = new TaskCompletionSource();
        var vm = Make(async (_, _, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return new ImportAttempt(null); });
        vm.ReplaceExisting = true;

        var running = vm.ImportCommand.ExecuteAsync(null);
        await started.Task;
        vm.CancelImport();
        await running;

        Assert.Equal("Import cancelled. 'Modded' was not changed.", vm.ResultTitle);
    }

    [Fact]
    public async Task ACancellationThatEscapesTheRunnerIsStillACancellation()
    {
        var vm = Make((_, _, _) => throw new OperationCanceledException());

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.True(vm.Attempt!.Cancelled);
        Assert.Contains("cancelled", vm.ResultTitle);
    }

    [Fact]
    public async Task AnAbortedReplaceIsAFailureThatListsWhatWentWrong()
    {
        var vm = Make((_, _, _) => Task.FromResult(new ImportAttempt(
            new ImportResult(false, "Modded", 2, 0, ["Owner-Mod2 1.0.0: no longer on Thunderstore"], []))));
        vm.ReplaceExisting = true;

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal("✖", vm.ResultIcon);
        Assert.Equal("Nothing was changed. 'Modded' is exactly as it was, because 1 mod couldn't be installed.", vm.ResultTitle);
        Assert.Equal(["Owner-Mod2 1.0.0: no longer on Thunderstore"], vm.ResultDetails);
        Assert.True(vm.HasDetails);
    }

    [Fact]
    public async Task ACreateThatLostSomeModsIsAWarningThatNamesThem()
    {
        var vm = Make((_, _, _) => Task.FromResult(new ImportAttempt(
            Done(mods: 2, failed: ["Owner-Mod3 1.0.0: offline"], notes: ["Owner-Mod1 1.0.0 is gone from Thunderstore, so 1.1.0 was installed instead."]))));

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal("!", vm.ResultIcon);
        Assert.Equal("'Friends pack' was created, but 1 mod couldn't be installed.", vm.ResultTitle);
        Assert.Equal("Owner-Mod3 1.0.0: offline", vm.ResultDetails[0]);
        Assert.Contains("1.1.0 was installed instead", vm.ResultDetails[1]);
    }

    [Fact]
    public async Task AProblemThatStoppedTheImportIsShownAsAFailure()
    {
        var vm = Make((_, _, _) => Task.FromResult(new ImportAttempt(null, "Close Valheim before replacing the active profile.")));

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal("✖", vm.ResultIcon);
        Assert.Equal("Close Valheim before replacing the active profile.", vm.ResultTitle);
    }

    [Fact]
    public async Task AnInvalidChoiceNeverReachesTheRunner()
    {
        var calls = 0;
        var vm = Make((_, _, _) => { calls++; return Task.FromResult(new ImportAttempt(Done())); });
        vm.NewName = "Default"; // taken

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.Equal(0, calls);
        Assert.True(vm.IsEditing);
    }

    [Fact]
    public async Task UnfinishedDownloadsAreResetWhenTheImportEnds()
    {
        var vm = Make(async (_, progress, ct) =>
        {
            progress.Report(new ImportProgress("Installing Owner-Mod1 (1/3)…", 0.1, 0, ModImportState.Downloading, 0.2));
            await Task.Delay(50, CancellationToken.None);
            throw new OperationCanceledException();
        });

        await vm.ImportCommand.ExecuteAsync(null);

        Assert.All(vm.Mods, m => Assert.NotEqual(ModImportState.Downloading, m.State));
    }
}

public class ExportProfileViewModelTests
{
    private static readonly ExportSummary Summary = new(5, 2, 0);

    private static ExportProfileViewModel Make(
        Func<string, string, ExportSummary>? export = null, Func<string, Task<string?>>? pick = null,
        string? selected = "Modded") =>
        new(["Default", "Modded"], selected, export ?? ((_, _) => Summary), pick ?? (_ => Task.FromResult<string?>(null)));

    [Fact]
    public void OpensOnTheSelectedProfileOrTheFirstWhenThatIsGone()
    {
        Assert.Equal("Modded", Make(selected: "Modded").SelectedProfile);
        Assert.Equal("Default", Make(selected: "Deleted").SelectedProfile);
        Assert.Equal("Default", Make(selected: null).SelectedProfile);
    }

    [Fact]
    public void CannotExportUntilALocationIsChosen()
    {
        var vm = Make();

        Assert.False(vm.CanExport);
        vm.Location = "/x/a.mhprofile";
        Assert.True(vm.CanExport);
    }

    [Fact]
    public async Task BrowseSuggestsTheProfilesNameAndAddsTheExtension()
    {
        string? suggested = null;
        var vm = Make(pick: name => { suggested = name; return Task.FromResult<string?>("/x/chosen"); });

        await vm.BrowseCommand.ExecuteAsync(null);

        Assert.Equal("Modded.mhprofile", suggested);
        Assert.Equal("/x/chosen.mhprofile", vm.Location);
    }

    [Fact]
    public async Task CancellingBrowseKeepsTheCurrentLocation()
    {
        var vm = Make();
        vm.Location = "/x/keep.mhprofile";

        await vm.BrowseCommand.ExecuteAsync(null);

        Assert.Equal("/x/keep.mhprofile", vm.Location);
    }

    [Fact]
    public void ChoosingADifferentProfileClearsALocationChosenForTheOldOne()
    {
        var vm = Make();
        vm.Location = "/x/Modded.mhprofile";

        vm.SelectedProfile = "Default";

        Assert.Equal("", vm.Location);
        Assert.False(vm.CanExport);
    }

    [Fact]
    public async Task ASuccessfulExportSaysSoAndLocksTheDialogToClosing()
    {
        (string Profile, string Path)? called = null;
        var vm = Make(export: (p, path) => { called = (p, path); return Summary; });
        vm.Location = "/x/Modded.mhprofile";

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.Equal(("Modded", "/x/Modded.mhprofile"), called);
        Assert.True(vm.Succeeded);
        Assert.True(vm.HasResult);
        Assert.False(vm.Failed);
        Assert.Equal("Exported 'Modded': 5 mods and 2 settings files.", vm.Result);
        Assert.Equal("✔", vm.ResultIcon);
        Assert.Equal("Close", vm.CloseLabel);
        Assert.False(vm.CanExport); // can't export twice by accident
        Assert.False(vm.CanChange);
        Assert.Equal(new ExportOutcome("Modded", "/x/Modded.mhprofile", Summary), vm.Outcome);
        Assert.Equal("/x", vm.SavedFolder);
        Assert.Contains("private", vm.PrivacyNote);
    }

    [Fact]
    public async Task AFailedExportSaysWhyAndLetsTheUserTryAgain()
    {
        var fail = true;
        var vm = Make(export: (_, _) => fail ? throw new IOException("Disk full") : Summary);
        vm.Location = "/x/Modded.mhprofile";

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.True(vm.Failed);
        Assert.False(vm.Succeeded);
        Assert.Equal("Couldn't export: Disk full", vm.Result);
        Assert.Equal("✖", vm.ResultIcon);
        Assert.Equal("Cancel", vm.CloseLabel);
        Assert.Null(vm.Outcome);
        Assert.True(vm.CanExport);

        fail = false;
        await vm.ExportCommand.ExecuteAsync(null);

        Assert.True(vm.Succeeded);
        Assert.Equal("Exported 'Modded': 5 mods and 2 settings files.", vm.Result);
    }

    [Fact]
    public async Task APermissionErrorIsReportedToo()
    {
        var vm = Make(export: (_, _) => throw new UnauthorizedAccessException("Access to the path is denied."));
        vm.Location = "/root/x.mhprofile";

        await vm.ExportCommand.ExecuteAsync(null);

        Assert.StartsWith("Couldn't export:", vm.Result);
    }

    [Fact]
    public async Task PickingANewLocationClearsAnOldFailureMessage()
    {
        var vm = Make(export: (_, _) => throw new IOException("nope"), pick: _ => Task.FromResult<string?>("/y/z.mhprofile"));
        vm.Location = "/x/a.mhprofile";
        await vm.ExportCommand.ExecuteAsync(null);
        Assert.True(vm.HasResult);

        await vm.BrowseCommand.ExecuteAsync(null);

        Assert.False(vm.HasResult);
    }
}

/// <summary>Stands in for the file pickers and the import dialog.</summary>
internal sealed class FakeDialogs : IFileDialogs
{
    public string? SavePath { get; set; }
    public string? OpenPath { get; set; }

    public ImportProfileViewModel? Shown { get; private set; }
    public string? SuggestedName { get; private set; }
    public string? FolderToPick { get; set; }
    public string? FolderTitle { get; private set; }

    public Task<string?> PickFolderAsync(string title)
    {
        FolderTitle = title;
        return Task.FromResult(FolderToPick);
    }

    public Func<ExportProfileViewModel, Task> DriveExport { get; set; } = _ => Task.CompletedTask;
    public ExportProfileViewModel? ExportShown { get; private set; }

    public Task ShowExportAsync(ExportProfileViewModel viewModel)
    {
        ExportShown = viewModel;
        return DriveExport(viewModel);
    }

    public Task<string?> PickSavePathAsync(string suggestedName)
    {
        SuggestedName = suggestedName;
        return Task.FromResult(SavePath);
    }

    public Task<string?> PickOpenPathAsync() => Task.FromResult(OpenPath);

    public Task ShowImportAsync(ImportProfileViewModel viewModel)
    {
        Shown = viewModel;
        return Task.CompletedTask;
    }
}

/// <summary>
/// The export and import buttons, driven through the real view model against a temporary data folder.
/// They share a process-wide environment variable, so they never run alongside other tests that set it.
/// </summary>
[Collection("DataRoot")]
public class ProfileExportImportFlowTests
{
    private static string Cfg(string overlay, string file) =>
        System.IO.Path.Combine(overlay, "BepInEx", "config", file);

    /// <summary>A data folder holding one profile with a mod and a settings file, and a view model pointed at it.</summary>
    private sealed class Flow : IDisposable
    {
        private readonly string? _previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

        public TempDir Dir { get; } = new();
        public ProfileStore Store { get; }
        public FakeDialogs Dialogs { get; } = new();
        public MainViewModel Vm { get; }

        public Flow()
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Dir.Path);
            Store = new ProfileStore(MintHeimLoader.Core.AppPaths.DataRoot);

            var installer = new ModInstaller(Store);
            var profile = Store.Create("Source");
            installer.Install(profile, "Owner-Alpha", "1.0.0", Dir.Zip("alpha.zip", ("Alpha.dll", "a")), false);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Cfg(Store.OverlayPath("Source"), "owner.alpha.cfg"))!);
            File.WriteAllText(Cfg(Store.OverlayPath("Source"), "owner.alpha.cfg"), "Speed = 9");
            Store.Save(profile);

            Vm = new MainViewModel(autoDetectGame: () => null) { Dialogs = Dialogs }; // never touches a real Valheim install
            foreach (var name in Store.List()) Vm.Profiles.Add(name); // the app fills this at startup
        }

        public string OutputFile => System.IO.Path.Combine(Dir.Path, "out");

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", _previous);
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task ExportDialogOpensOnTheSelectedProfileWithAllProfilesToChooseFrom()
    {
        using var flow = new Flow();
        flow.Vm.SelectedProfileName = "Source";

        await flow.Vm.ExportProfileCommand.ExecuteAsync(null);

        Assert.Equal("Source", flow.Dialogs.ExportShown!.SelectedProfile);
        Assert.Equal(["Source"], flow.Dialogs.ExportShown.Profiles);
    }

    [Fact]
    public async Task ExportThroughTheDialogWritesTheChosenProfileAndReportsInTheStatusBar()
    {
        using var flow = new Flow();
        flow.Dialogs.SavePath = flow.OutputFile; // no extension typed
        flow.Dialogs.DriveExport = async dialog =>
        {
            await dialog.BrowseCommand.ExecuteAsync(null);
            await dialog.ExportCommand.ExecuteAsync(null);
        };

        await flow.Vm.ExportProfileCommand.ExecuteAsync(null);

        Assert.Equal("Source.mhprofile", flow.Dialogs.SuggestedName);
        var archive = ProfileArchiveFile.Read(flow.OutputFile + ".mhprofile");
        Assert.Equal("Source", archive.Name);
        Assert.Equal(["Owner-Alpha"], archive.Mods.Select(m => m.FullName));
        Assert.Equal(["owner.alpha.cfg"], archive.ConfigFiles);
        Assert.Contains("Exported 'Source' (1 mods, 1 settings files)", flow.Vm.Status);
    }

    [Fact]
    public async Task ClosingTheExportDialogWithoutExportingLeavesTheStatusAlone()
    {
        using var flow = new Flow();
        var before = flow.Vm.Status;

        await flow.Vm.ExportProfileCommand.ExecuteAsync(null);

        Assert.Equal(before, flow.Vm.Status);
        Assert.Empty(Directory.GetFiles(flow.Dir.Path, "*.mhprofile"));
    }

    [Fact]
    public void DeletingTheActiveProfileIsRefusedWithAClearNotice()
    {
        using var flow = new Flow();
        flow.Store.Create("Other");
        flow.Vm.Profiles.Add("Other");
        flow.Vm.SelectedProfileName = "Source";
        flow.Vm.ActiveProfileName = "Source";

        flow.Vm.DeleteProfileCommand.Execute(null);

        Assert.True(flow.Vm.HasNotice);
        Assert.Contains("Can't delete 'Source' because it's the active profile", flow.Vm.Notice);
        Assert.Contains("Select another profile", flow.Vm.Notice);
        Assert.Equal(flow.Vm.Notice, flow.Vm.Status);
        Assert.True(flow.Store.Exists("Source"));
    }

    [Fact]
    public void TheNoticeGoesAwayOnceAnotherProfileIsSelected()
    {
        using var flow = new Flow();
        flow.Store.Create("Other");
        flow.Vm.Profiles.Add("Other");
        flow.Vm.SelectedProfileName = "Source";
        flow.Vm.ActiveProfileName = "Source";
        flow.Vm.DeleteProfileCommand.Execute(null);
        Assert.True(flow.Vm.HasNotice);

        flow.Vm.SelectedProfileName = "Other";

        Assert.False(flow.Vm.HasNotice);
    }

    [Fact]
    public void DeletingYourOnlyProfileIsRefusedWithANotice()
    {
        using var flow = new Flow();
        flow.Vm.SelectedProfileName = "Source";

        flow.Vm.DeleteProfileCommand.Execute(null);

        Assert.Contains("only profile", flow.Vm.Notice);
        Assert.True(flow.Store.Exists("Source"));
    }

    [Fact]
    public void DeletingAnInactiveProfileWorksAndShowsNoNotice()
    {
        using var flow = new Flow();
        flow.Store.Create("Other");
        flow.Vm.Profiles.Add("Other");
        flow.Vm.SelectedProfileName = "Other";
        flow.Vm.ActiveProfileName = "Source";

        flow.Vm.DeleteProfileCommand.Execute(null);

        Assert.False(flow.Store.Exists("Other"));
        Assert.False(flow.Vm.HasNotice);
        Assert.Equal("Deleted 'Other'.", flow.Vm.Status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void NewWithNoNameAsksForOne(string typed)
    {
        using var flow = new Flow();
        flow.Vm.NewProfileName = typed;

        flow.Vm.CreateProfileCommand.Execute(null);

        Assert.True(flow.Vm.HasNotice);
        Assert.Contains("Type a name for the new profile", flow.Vm.Notice);
        Assert.Equal(flow.Vm.Notice, flow.Vm.Status);
        Assert.Equal(["Source"], flow.Store.List());
    }

    [Fact]
    public void TypingANameClearsTheNoticeAndNewThenWorks()
    {
        using var flow = new Flow();
        flow.Vm.CreateProfileCommand.Execute(null);
        Assert.True(flow.Vm.HasNotice);

        flow.Vm.NewProfileName = "Fresh";
        Assert.False(flow.Vm.HasNotice);

        flow.Vm.CreateProfileCommand.Execute(null);

        Assert.Contains("Fresh", flow.Store.List());
        Assert.False(flow.Vm.HasNotice);
        Assert.Equal("Created profile 'Fresh'.", flow.Vm.Status);
    }

    [Fact]
    public void NewWithATakenNameExplainsInTheNotice()
    {
        using var flow = new Flow();
        flow.Vm.NewProfileName = "Source";

        flow.Vm.CreateProfileCommand.Execute(null);

        Assert.True(flow.Vm.HasNotice);
        Assert.Contains("Source", flow.Vm.Notice);
    }

    [Fact]
    public void CopyWithNoNameAsksForOne()
    {
        using var flow = new Flow();
        flow.Vm.SelectedProfileName = "Source";

        flow.Vm.CloneProfileCommand.Execute(null);

        Assert.Contains("Type a name for the copy", flow.Vm.Notice);
        Assert.Equal(["Source"], flow.Store.List());
    }

    [Fact]
    public async Task ImportingAFileThatIsNotAProfileExplainsAndShowsNoDialog()
    {
        using var flow = new Flow();
        var bogus = System.IO.Path.Combine(flow.Dir.Path, "bogus.mhprofile");
        File.WriteAllText(bogus, "not a zip");
        flow.Dialogs.OpenPath = bogus;

        await flow.Vm.ImportProfileCommand.ExecuteAsync(null);

        Assert.Equal("That isn't a MintHeimLoader profile file.", flow.Vm.Status);
        Assert.Null(flow.Dialogs.Shown);
    }

    [Fact]
    public async Task ImportingAMissingFileReportsInsteadOfCrashing()
    {
        using var flow = new Flow();
        flow.Dialogs.OpenPath = System.IO.Path.Combine(flow.Dir.Path, "gone.mhprofile");

        await flow.Vm.ImportProfileCommand.ExecuteAsync(null);

        Assert.Null(flow.Dialogs.Shown);
        Assert.NotEqual("Starting…", flow.Vm.Status);
    }

    [Fact]
    public async Task ImportAsksToWaitUntilTheCatalogHasLoadedAndShowsNoDialog()
    {
        using var flow = new Flow();
        var file = flow.OutputFile + ".mhprofile";
        ProfileArchiveFile.Export(flow.Store, flow.Store.Load("Source"), file);
        flow.Dialogs.OpenPath = file;

        await flow.Vm.ImportProfileCommand.ExecuteAsync(null);

        Assert.Contains("Wait for the Thunderstore catalog", flow.Vm.Status);
        Assert.Null(flow.Dialogs.Shown);
        Assert.Equal(["Source"], flow.Store.List());
    }
}

/// <summary>xunit runs test classes in parallel; tests that point the app at a temporary data folder must not overlap.</summary>
[CollectionDefinition("DataRoot", DisableParallelization = true)]
public class DataRootCollection;
