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
        Assert.Equal(["Owner-Mod1 1.0.0", "Owner-Mod2 1.0.0  (disabled)", "Owner-Mod3 1.0.0"], vm.Mods);
    }

    [Fact]
    public void TheSummaryUsesSingularNouns()
    {
        var archive = new ProfileArchive("Solo", default, [new ArchivedMod("A-B", "1.0.0", true, false)], ["a.cfg"], 1);

        Assert.Equal("1 mod  ·  1 settings file", new ImportProfileViewModel(archive, [], null).Summary);
    }
}

/// <summary>Stands in for the file pickers and the import dialog.</summary>
internal sealed class FakeDialogs : IFileDialogs
{
    public string? SavePath { get; set; }
    public string? OpenPath { get; set; }
    public Func<ImportProfileViewModel, ImportChoice?> Choose { get; set; } = _ => null;
    public ImportProfileViewModel? Shown { get; private set; }
    public string? SuggestedName { get; private set; }

    public Task<string?> PickSavePathAsync(string suggestedName)
    {
        SuggestedName = suggestedName;
        return Task.FromResult(SavePath);
    }

    public Task<string?> PickOpenPathAsync() => Task.FromResult(OpenPath);

    public Task<ImportChoice?> ChooseImportAsync(ImportProfileViewModel viewModel)
    {
        Shown = viewModel;
        return Task.FromResult(Choose(viewModel));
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

            Vm = new MainViewModel { Dialogs = Dialogs };
        }

        public string OutputFile => System.IO.Path.Combine(Dir.Path, "out");

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", _previous);
            Dir.Dispose();
        }
    }

    [Fact]
    public async Task ExportWritesTheSelectedProfileAndAddsTheExtension()
    {
        using var flow = new Flow();
        flow.Vm.SelectedProfileName = "Source";
        flow.Dialogs.SavePath = flow.OutputFile; // no extension typed

        await flow.Vm.ExportProfileCommand.ExecuteAsync(null);

        Assert.Equal("Source.mhprofile", flow.Dialogs.SuggestedName);
        var archive = ProfileArchiveFile.Read(flow.OutputFile + ".mhprofile");
        Assert.Equal("Source", archive.Name);
        Assert.Equal(["Owner-Alpha"], archive.Mods.Select(m => m.FullName));
        Assert.Equal(["owner.alpha.cfg"], archive.ConfigFiles);
        Assert.Contains("Exported 'Source' (1 mods, 1 settings files)", flow.Vm.Status);
        Assert.Contains("private", flow.Vm.Status);
    }

    [Fact]
    public async Task CancellingTheSaveDialogExportsNothing()
    {
        using var flow = new Flow();
        flow.Vm.SelectedProfileName = "Source";
        var before = flow.Vm.Status;

        await flow.Vm.ExportProfileCommand.ExecuteAsync(null);

        Assert.Equal(before, flow.Vm.Status);
        Assert.Empty(Directory.GetFiles(flow.Dir.Path, "*.mhprofile"));
    }

    [Fact]
    public async Task ExportToAnUnwritableFolderReportsInsteadOfCrashing()
    {
        using var flow = new Flow();
        flow.Vm.SelectedProfileName = "Source";
        flow.Dialogs.SavePath = System.IO.Path.Combine(flow.Dir.Path, "missing-folder", "x.mhprofile");

        await flow.Vm.ExportProfileCommand.ExecuteAsync(null);

        Assert.StartsWith("Couldn't export:", flow.Vm.Status);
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
    public async Task CancellingTheImportDialogChangesNothing()
    {
        using var flow = new Flow();
        var file = flow.OutputFile + ".mhprofile";
        ProfileArchiveFile.Export(flow.Store, flow.Store.Load("Source"), file);
        flow.Dialogs.OpenPath = file;

        await flow.Vm.ImportProfileCommand.ExecuteAsync(null);

        Assert.NotNull(flow.Dialogs.Shown);
        Assert.Equal(["Source"], flow.Store.List());
    }

    [Fact]
    public async Task ImportAsksToWaitUntilTheCatalogHasLoaded()
    {
        using var flow = new Flow();
        var file = flow.OutputFile + ".mhprofile";
        ProfileArchiveFile.Export(flow.Store, flow.Store.Load("Source"), file);
        flow.Dialogs.OpenPath = file;
        flow.Dialogs.Choose = vm => vm.TryBuildChoice();

        await flow.Vm.ImportProfileCommand.ExecuteAsync(null);

        Assert.Contains("Wait for the Thunderstore catalog", flow.Vm.Status);
        Assert.Equal(["Source"], flow.Store.List());
    }
}

/// <summary>xunit runs test classes in parallel; tests that point the app at a temporary data folder must not overlap.</summary>
[CollectionDefinition("DataRoot", DisableParallelization = true)]
public class DataRootCollection;
