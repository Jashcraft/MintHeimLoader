using MintHeimLoader.App.ViewModels;
using MintHeimLoader.Core.Diagnostics;

namespace MintHeimLoader.Tests;

public class SetupViewModelTests
{
    private static SetupReport ReportWith(params CheckResult[] checks) => new(checks, [], null);

    [Fact]
    public void ADisableRowGetsAButtonThatPassesTheModsToTheCallback()
    {
        IReadOnlyList<string>? received = null;
        var vm = new SetupViewModel(() => { }, names => received = names);

        vm.Apply(ReportWith(new CheckResult("Game", CheckState.Warning, "stalled", "fix", null, ["Advize-PlantEverything"])));

        var row = Assert.Single(vm.Checks);
        Assert.True(row.HasAction);
        Assert.Equal("Disable PlantEverything", row.ActionLabel);

        row.RunActionCommand.Execute(null);

        Assert.Equal(["Advize-PlantEverything"], received);
    }

    [Fact]
    public void SeveralSuspectsAreSummarised()
    {
        var vm = new SetupViewModel(() => { }, _ => { });

        vm.Apply(ReportWith(new CheckResult("Game", CheckState.Warning, "x", null, null, ["A-One", "B-Two"])));

        Assert.Equal("Disable 2 mods", vm.Checks[0].ActionLabel);
    }

    [Fact]
    public void RowsWithoutSuspectsHaveNoButton()
    {
        var vm = new SetupViewModel(() => { }, _ => { });

        vm.Apply(ReportWith(
            new CheckResult("A", CheckState.Pass, "ok"),
            new CheckResult("B", CheckState.Warning, "x", "fix", null, [])));

        Assert.All(vm.Checks, c => Assert.False(c.HasAction));
    }

    [Fact]
    public void DescribeFolderSaysWhatIsInsideForTroubleshooting()
    {
        using var dir = new TempDir();

        Assert.Equal("not created yet", SetupViewModel.DescribeFolder(System.IO.Path.Combine(dir.Path, "nope")));
        Assert.Equal("empty", SetupViewModel.DescribeFolder(dir.Path));

        File.WriteAllBytes(System.IO.Path.Combine(dir.Path, "a.zip"), new byte[2000]);
        Assert.Equal("1 file, under 1 MB", SetupViewModel.DescribeFolder(dir.Path));

        File.WriteAllBytes(System.IO.Path.Combine(dir.Path, "b.zip"), new byte[3 * 1_048_576]);
        Assert.Equal("2 files, 3 MB", SetupViewModel.DescribeFolder(dir.Path));

        File.WriteAllBytes(System.IO.Path.Combine(dir.Path, "c.zip"), new byte[20 * 1_048_576]);
        Assert.Equal("3 files, 23 MB", SetupViewModel.DescribeFolder(dir.Path));
    }

    [Fact]
    public void DescribeFolderCanIgnoreSubfolders()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(System.IO.Path.Combine(dir.Path, "sub"));
        File.WriteAllBytes(System.IO.Path.Combine(dir.Path, "sub", "deep.bin"), new byte[10]);

        Assert.Equal("empty", SetupViewModel.DescribeFolder(dir.Path, SearchOption.TopDirectoryOnly));
        Assert.Equal("1 file, under 1 MB", SetupViewModel.DescribeFolder(dir.Path));
    }

    [Fact]
    public void ApplyFillsInTheFolderSummaries()
    {
        var vm = new SetupViewModel(() => { });

        vm.Apply(ReportWith(new CheckResult("Game", CheckState.Pass, "ok", null, null, null)));

        Assert.NotEqual("", vm.DownloadsSummary);
        Assert.NotEqual("", vm.ProfilesSummary);
        Assert.EndsWith("downloads", vm.DownloadsFolder);
        Assert.EndsWith("profiles", vm.ProfilesFolder);
    }
}
