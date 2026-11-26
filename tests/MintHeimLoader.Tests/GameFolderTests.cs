using MintHeimLoader.App.ViewModels;
using MintHeimLoader.Core;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Game;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public class GameFolderRulesTests
{
    private static string Native(TempDir dir, string name = "Valheim")
    {
        var game = System.IO.Path.Combine(dir.Path, name);
        Directory.CreateDirectory(game);
        File.WriteAllText(System.IO.Path.Combine(game, "valheim.x86_64"), "");
        return game;
    }

    [Fact]
    public void ARealGameFolderLooksLikeValheimWhetherNativeWindowsOrJustItsDataFolder()
    {
        using var dir = new TempDir();
        Assert.True(GameLocator.LooksLikeValheim(Native(dir)));

        var windows = System.IO.Path.Combine(dir.Path, "Win");
        Directory.CreateDirectory(windows);
        File.WriteAllText(System.IO.Path.Combine(windows, "valheim.exe"), "");
        Assert.True(GameLocator.LooksLikeValheim(windows));

        var dataOnly = System.IO.Path.Combine(dir.Path, "Data");
        Directory.CreateDirectory(System.IO.Path.Combine(dataOnly, "valheim_Data"));
        Assert.True(GameLocator.LooksLikeValheim(dataOnly));
    }

    [Fact]
    public void OtherFoldersAndMissingOnesDoNot()
    {
        using var dir = new TempDir();

        Assert.False(GameLocator.LooksLikeValheim(dir.Path));
        Assert.False(GameLocator.LooksLikeValheim(System.IO.Path.Combine(dir.Path, "nope")));
    }

    [Fact]
    public void FromChoiceAcceptsTheFolderItself()
    {
        using var dir = new TempDir();
        var game = Native(dir);

        Assert.Equal(game, GameLocator.FromChoice(game));
    }

    [Theory]
    [InlineData("steam/steamapps/common")] // the folder that contains Valheim
    [InlineData("steam/steamapps")]        // a Steam library's steamapps folder
    [InlineData("steam")]                  // a Steam library root
    public void FromChoiceForgivesPickingAFolderAbove(string picked)
    {
        using var dir = new TempDir();
        var game = System.IO.Path.Combine(dir.Path, "steam", "steamapps", "common", "Valheim");
        Directory.CreateDirectory(game);
        File.WriteAllText(System.IO.Path.Combine(game, "valheim.x86_64"), "");

        Assert.Equal(game, GameLocator.FromChoice(System.IO.Path.Combine(dir.Path, picked)));
    }

    [Fact]
    public void FromChoiceRejectsFoldersWithoutTheGame()
    {
        using var dir = new TempDir();

        Assert.Null(GameLocator.FromChoice(dir.Path));
        Assert.Null(GameLocator.FromChoice(""));
        Assert.Null(GameLocator.FromChoice("   "));
    }

    [Fact]
    public void ResolvePrefersAChosenFolderThatStillWorks()
    {
        using var dir = new TempDir();
        var chosen = Native(dir);

        var location = GameLocator.Resolve(chosen, () => "/auto/Valheim");

        Assert.Equal(new GameLocator.Location(chosen, GameLocator.Source.ChosenByUser), location);
    }

    [Fact]
    public void ResolveFallsBackToDetectionWhenTheChoiceIsGoneOrUnset()
    {
        Assert.Equal(new GameLocator.Location("/auto/Valheim", GameLocator.Source.Automatic),
            GameLocator.Resolve("/gone/Valheim", () => "/auto/Valheim"));
        Assert.Equal(new GameLocator.Location("/auto/Valheim", GameLocator.Source.Automatic),
            GameLocator.Resolve(null, () => "/auto/Valheim"));
        Assert.Null(GameLocator.Resolve(null, () => null));
    }
}

public class AppSettingsStoreTests
{
    [Fact]
    public void SettingsRoundTripAndDefaultToNothingChosen()
    {
        using var dir = new TempDir();
        var store = new AppSettingsStore(System.IO.Path.Combine(dir.Path, "sub", "settings.json"));
        Assert.Null(store.Load().GameDirectory);

        store.Save(new AppSettings { GameDirectory = "/games/Valheim" });

        Assert.Equal("/games/Valheim", store.Load().GameDirectory);
        Assert.False(File.Exists(System.IO.Path.Combine(dir.Path, "sub", "settings.json.tmp")));
    }

    [Fact]
    public void ADamagedSettingsFileIsIgnored()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "settings.json");
        File.WriteAllText(path, "{ not json");

        Assert.Null(new AppSettingsStore(path).Load().GameDirectory);
    }
}

public class SetupGameFolderViewModelTests
{
    [Fact]
    public void ShowGameFolderSaysWhereItCameFrom()
    {
        var vm = new SetupViewModel(() => { });

        vm.ShowGameFolder(null);
        Assert.False(vm.HasGameFolder);
        Assert.Equal("Not found", vm.GameFolder);
        Assert.Equal("not found", vm.GameFolderSource);

        vm.ShowGameFolder(new GameLocator.Location("/g/Valheim", GameLocator.Source.Automatic));
        Assert.True(vm.HasGameFolder);
        Assert.False(vm.IsGameFolderChosen);
        Assert.Equal("found automatically", vm.GameFolderSource);

        vm.ShowGameFolder(new GameLocator.Location("/g/Valheim", GameLocator.Source.ChosenByUser));
        Assert.True(vm.IsGameFolderChosen);
        Assert.Equal("chosen by you", vm.GameFolderSource);
        Assert.Equal("/g/Valheim", vm.GameFolder);
    }

    [Fact]
    public void ACheckThatOffersTheGameFolderGetsAChooseButton()
    {
        var chose = 0;
        var vm = new SetupViewModel(() => { }, chooseGameFolder: () => chose++);

        vm.Apply(new SetupReport([new CheckResult("Valheim is installed", CheckState.Fail, "not found", "fix", OffersGameFolder: true)], [], null));

        var row = Assert.Single(vm.Checks);
        Assert.Equal("Choose folder…", row.ActionLabel);
        Assert.True(row.HasAction);
        row.RunActionCommand.Execute(null);
        Assert.Equal(1, chose);
    }

    [Fact]
    public void WithoutAHandlerThereIsNoButton()
    {
        var vm = new SetupViewModel(() => { });

        vm.Apply(new SetupReport([new CheckResult("Valheim is installed", CheckState.Fail, "x", "fix", OffersGameFolder: true)], [], null));

        Assert.False(vm.Checks[0].HasAction);
    }

    [Fact]
    public void TheCheckerOffersTheButtonOnlyWhenValheimIsMissing()
    {
        CheckResult Game(string? dir) => SetupChecker.Evaluate(new SetupInputs(
            dir, null, null, null, new LaunchOptionsLookup(true, null), null)).Checks[0];

        Assert.True(Game(null).OffersGameFolder);
        Assert.Contains("choose its folder", Game(null).Fix);
        Assert.False(Game("/g/Valheim").OffersGameFolder);
    }
}

[Collection("DataRoot")]
public class GameFolderFlowTests
{
    private sealed class Flow : IDisposable
    {
        private readonly string? _previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");

        public TempDir Dir { get; } = new();
        public FakeDialogs Dialogs { get; } = new();
        public string? Auto { get; set; }
        public MainViewModel Vm { get; private set; }

        public Flow()
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Dir.Path);
            Vm = Start();
        }

        /// <summary>A fresh view model over the same data folder, as after restarting the app.</summary>
        public MainViewModel Start() => Vm = new MainViewModel(() => Auto) { Dialogs = Dialogs };

        public string MakeGame(string name = "Valheim")
        {
            var game = System.IO.Path.Combine(Dir.Path, "steam", "steamapps", "common", name);
            Directory.CreateDirectory(game);
            File.WriteAllText(System.IO.Path.Combine(game, "valheim.x86_64"), "");
            return game;
        }

        public string SettingsFile => System.IO.Path.Combine(AppPaths.DataRoot, "settings.json");

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", _previous);
            Dir.Dispose();
        }
    }

    [Fact]
    public void WhenValheimIsNotFoundTheUserIsToldHowToLocateIt()
    {
        using var flow = new Flow();

        Assert.False(flow.Vm.CanUseGame);
        Assert.Contains("Choose folder", flow.Vm.GameStatus);
        Assert.False(flow.Vm.Setup.HasGameFolder);
    }

    [Fact]
    public void ChoosingAFolderUsesItSavesItAndSurvivesARestart()
    {
        using var flow = new Flow();
        var game = flow.MakeGame();
        flow.Dialogs.FolderToPick = game;

        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);

        Assert.Equal("Choose your Valheim folder", flow.Dialogs.FolderTitle);
        Assert.True(flow.Vm.CanUseGame);
        Assert.Equal(game, flow.Vm.GameStatus);
        Assert.Equal(game, flow.Vm.Setup.GameFolder);
        Assert.True(flow.Vm.Setup.IsGameFolderChosen);
        Assert.Equal("chosen by you", flow.Vm.Setup.GameFolderSource);
        Assert.Equal("", flow.Vm.Setup.GameFolderMessage);
        Assert.Contains(game, flow.Vm.Status);

        var restarted = flow.Start();
        Assert.True(restarted.CanUseGame);
        Assert.Equal(game, restarted.Setup.GameFolder);
        Assert.True(restarted.Setup.IsGameFolderChosen);
    }

    [Fact]
    public void PickingTheFolderAboveValheimIsForgiven()
    {
        using var flow = new Flow();
        var game = flow.MakeGame();
        flow.Dialogs.FolderToPick = System.IO.Path.GetDirectoryName(game); // …/steamapps/common

        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);

        Assert.Equal(game, flow.Vm.Setup.GameFolder);
    }

    [Fact]
    public void AFolderWithoutValheimIsRefusedWithAnExplanationAndNothingChanges()
    {
        using var flow = new Flow();
        flow.Dialogs.FolderToPick = flow.Dir.Path;

        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);

        Assert.False(flow.Vm.CanUseGame);
        Assert.Contains("doesn't look like a Valheim folder", flow.Vm.Setup.GameFolderMessage);
        Assert.Contains("valheim.x86_64", flow.Vm.Setup.GameFolderMessage);
        Assert.Equal(flow.Vm.Setup.GameFolderMessage, flow.Vm.Status);
        Assert.False(File.Exists(flow.SettingsFile));
    }

    [Fact]
    public void CancellingThePickerChangesNothing()
    {
        using var flow = new Flow();
        flow.Dialogs.FolderToPick = null;
        var before = flow.Vm.Status;

        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);

        Assert.Equal(before, flow.Vm.Status);
        Assert.False(flow.Vm.CanUseGame);
    }

    [Fact]
    public void GoingBackToAutomaticForgetsTheChoice()
    {
        using var flow = new Flow();
        var chosen = flow.MakeGame("Mine");
        flow.Auto = "/auto/Valheim";
        flow.Dialogs.FolderToPick = chosen;
        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);
        Assert.Equal(chosen, flow.Vm.Setup.GameFolder);

        flow.Vm.Setup.UseAutomaticGameFolderCommand.Execute(null);

        Assert.Equal("/auto/Valheim", flow.Vm.Setup.GameFolder);
        Assert.False(flow.Vm.Setup.IsGameFolderChosen);
        Assert.Null(new AppSettingsStore(flow.SettingsFile).Load().GameDirectory);
        Assert.Equal("/auto/Valheim", flow.Start().Setup.GameFolder);
    }

    [Fact]
    public void GoingBackToAutomaticWhenNothingIsFoundSaysSo()
    {
        using var flow = new Flow();
        flow.Dialogs.FolderToPick = flow.MakeGame();
        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);

        flow.Vm.Setup.UseAutomaticGameFolderCommand.Execute(null);

        Assert.False(flow.Vm.CanUseGame);
        Assert.Contains("wasn't found automatically", flow.Vm.Status);
    }

    [Fact]
    public void AChosenFolderThatHasSinceGoneFallsBackAndTellsTheUser()
    {
        using var flow = new Flow();
        new AppSettingsStore(flow.SettingsFile).Save(new AppSettings { GameDirectory = "/moved/Valheim" });
        flow.Auto = "/auto/Valheim";

        var vm = flow.Start();

        Assert.Equal("/auto/Valheim", vm.Setup.GameFolder);
        Assert.Contains("/moved/Valheim", vm.Setup.GameFolderMessage);
        Assert.Contains("no longer holds Valheim", vm.Setup.GameFolderMessage);
    }

    [Fact]
    public void TheFolderCannotBeChangedWhileAProfileIsActiveInIt()
    {
        using var flow = new Flow();
        var game = flow.MakeGame();
        flow.Dialogs.FolderToPick = game;
        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);

        // A profile gets linked into the folder (as Activate does).
        var store = new ProfileStore(AppPaths.DataRoot);
        store.Create("Source");
        Directory.CreateDirectory(System.IO.Path.Combine(store.OverlayPath("Source"), "BepInEx"));
        new ProfileActivator(game).Activate(store.OverlayPath("Source"));

        var other = flow.MakeGame("Other");
        flow.Dialogs.FolderToPick = other;
        flow.Vm.Setup.ChooseGameFolderCommand.Execute(null);
        flow.Vm.Setup.UseAutomaticGameFolderCommand.Execute(null);

        Assert.Equal(game, flow.Vm.Setup.GameFolder);
        Assert.Contains("Click Deactivate first", flow.Vm.Setup.GameFolderMessage);
        Assert.Equal(game, new AppSettingsStore(flow.SettingsFile).Load().GameDirectory);
    }
}
