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
}
