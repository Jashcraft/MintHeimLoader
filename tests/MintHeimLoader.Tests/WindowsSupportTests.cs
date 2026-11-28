using System.Text.Json;
using MintHeimLoader.Core;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Game;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public class WindowsPathTests
{
    [Fact]
    public void WindowsKeepsDataUnderLocalAppData()
    {
        using var dir = new TempDir();

        Assert.Equal(@"C:\Users\me\AppData\Local/MintHeimLoader".Replace('/', System.IO.Path.DirectorySeparatorChar),
            AppPaths.ResolveDataRoot(dir.Path, null, "/home/me", @"C:\Users\me\AppData\Local"));
    }

    [Fact]
    public void PortableModeStillBeatsLocalAppData()
    {
        using var dir = new TempDir();
        File.WriteAllText(System.IO.Path.Combine(dir.Path, AppPaths.PortableMarker), "");

        Assert.Equal(System.IO.Path.Combine(dir.Path, "data"),
            AppPaths.ResolveDataRoot(dir.Path, null, "/home/me", @"C:\Users\me\AppData\Local"));
    }

    [Fact]
    public void SteamFoldersFromTheRegistryComeFirstThenProgramFilesWithoutRepeats()
    {
        var roots = GameLocator.WindowsSteamRootCandidates(
            ["d:/games/steam", null, "", @"C:\Program Files (x86)\Steam\"],
            @"C:\Program Files (x86)", @"C:\Program Files").ToList();

        Assert.Equal([@"d:\games\steam", @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam"], roots);
    }

    [Fact]
    public void RegistryAndDefaultFolderThatDifferOnlyInCaseAreOneRoot()
    {
        var roots = GameLocator.WindowsSteamRootCandidates(
            ["c:/program files (x86)/steam"], @"C:\Program Files (x86)", null).ToList();

        Assert.Single(roots);
    }

    [Fact]
    public void TheGameFolderIsRecognisedByItsWindowsExecutable()
    {
        using var dir = new TempDir();
        File.WriteAllText(System.IO.Path.Combine(dir.Path, "valheim.exe"), "");

        Assert.True(GameLocator.LooksLikeValheim(dir.Path));
    }

    [Fact]
    public void PathsCompareWithoutRegardToATrailingSeparator()
    {
        Assert.True(PathUtil.Same("/a/b/", "/a/b"));
        Assert.True(PathUtil.Same("/a/b", "/a/b/"));
        Assert.False(PathUtil.Same("/a/b", "/a/c"));
    }
}

public class WindowsSetupTests
{
    private sealed class Scene : IDisposable
    {
        public TempDir Dir { get; } = new();
        public ProfileStore Store { get; }
        public string Game { get; }
        public ProfileManifest Profile { get; }

        public Scene()
        {
            Store = new ProfileStore(System.IO.Path.Combine(Dir.Path, "data"));
            Game = System.IO.Path.Combine(Dir.Path, "Valheim");
            Directory.CreateDirectory(Game);
            File.WriteAllText(System.IO.Path.Combine(Game, "valheim.exe"), "");
            Profile = Store.Create("Main");
            new ModInstaller(Store).Install(Profile, ModInstaller.LoaderPackage, "5.4.2300",
                Dir.Zip("loader.zip",
                    ("manifest.json", "{}"),
                    ("BepInExPack_Valheim/winhttp.dll", "loader"),
                    ("BepInExPack_Valheim/doorstop_config.ini", "ini"),
                    ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "x")),
                isDependency: true);
        }

        public string Overlay => Store.OverlayPath("Main");

        public SetupReport Run(string? active, LaunchOptionsLookup? launch = null) =>
            SetupChecker.Evaluate(new SetupInputs(Game, Profile, Overlay, active,
                launch ?? LaunchOptionsLookup.Unknown, null, LaunchMode.Windows));

        public void Dispose() => Dir.Dispose();
    }

    [Fact]
    public void WindowsIsDetectedWheneverTheSystemIsWindows()
    {
        using var dir = new TempDir();

        Assert.Equal(LaunchMode.Windows, LaunchModeDetector.Detect(dir.Path, "892970", [], windows: true));
        Assert.Equal(LaunchMode.Proton, LaunchModeDetector.Detect(dir.Path, "892970", [], windows: false));
    }

    [Fact]
    public void WindowsNeedsNoSteamLaunchOption()
    {
        using var scene = new Scene();

        var report = scene.Run(active: null, launch: new LaunchOptionsLookup(true, null));

        Assert.Equal(CheckState.Pass, report.Checks[3].State);
        Assert.Contains("No Steam launch option is needed", report.Checks[3].Title);
        Assert.Null(report.Checks[3].Copy);
    }

    [Fact]
    public void WindowsLoaderNeedsWinHttpAndNotTheLinuxScript()
    {
        using var scene = new Scene();

        Assert.Equal(CheckState.Pass, scene.Run(active: null).Checks[1].State);

        File.Delete(System.IO.Path.Combine(scene.Overlay, "winhttp.dll"));
        var loader = scene.Run(active: null).Checks[1];

        Assert.Equal(CheckState.Fail, loader.State);
        Assert.Contains("winhttp.dll", loader.Detail);
    }

    [Fact]
    public void AProfileActivatedByCopyingCountsAsActive()
    {
        using var scene = new Scene();
        new ProfileActivator(scene.Game, copyFiles: true).Activate(scene.Overlay);

        var report = scene.Run(active: scene.Overlay);

        Assert.Equal(CheckState.Pass, report.Checks[2].State);
        Assert.True(report.AllSetUp);
    }

    [Fact]
    public void ACopiedFileThatNoLongerMatchesTheProfileIsReportedAsChanged()
    {
        using var scene = new Scene();
        new ProfileActivator(scene.Game, copyFiles: true).Activate(scene.Overlay);
        File.WriteAllText(System.IO.Path.Combine(scene.Game, "winhttp.dll"), "something else");

        var active = scene.Run(active: scene.Overlay).Checks[2];

        Assert.Equal(CheckState.Fail, active.State);
        Assert.Contains("winhttp.dll", active.Detail);
    }
}

public class CopyingActivationTests
{
    private sealed class Scene : IDisposable
    {
        public TempDir Dir { get; } = new();
        public string Game { get; }
        public string Overlay { get; }

        public Scene()
        {
            Game = System.IO.Path.Combine(Dir.Path, "Valheim");
            Overlay = System.IO.Path.Combine(Dir.Path, "overlay");
            Directory.CreateDirectory(Game);
            File.WriteAllText(System.IO.Path.Combine(Game, "valheim.exe"), "game");
            Directory.CreateDirectory(System.IO.Path.Combine(Overlay, "BepInEx", "plugins"));
            File.WriteAllText(System.IO.Path.Combine(Overlay, "BepInEx", "plugins", "Mod.dll"), "mod");
            File.WriteAllText(System.IO.Path.Combine(Overlay, "winhttp.dll"), "loader");
            File.WriteAllText(System.IO.Path.Combine(Overlay, "doorstop_config.ini"), "ini");
        }

        public string InGame(string name) => System.IO.Path.Combine(Game, name);
        public void Dispose() => Dir.Dispose();
    }

    [Fact]
    public void FilesAreCopiedAndFoldersAreLinked()
    {
        using var scene = new Scene();

        new ProfileActivator(scene.Game, copyFiles: true).Activate(scene.Overlay);

        Assert.Equal("loader", File.ReadAllText(scene.InGame("winhttp.dll")));
        Assert.Null(new FileInfo(scene.InGame("winhttp.dll")).LinkTarget); // a real copy, no link
        Assert.NotNull(new DirectoryInfo(scene.InGame("BepInEx")).LinkTarget);
        Assert.True(File.Exists(scene.InGame("BepInEx/plugins/Mod.dll"))); // reached through the link
    }

    [Fact]
    public void DeactivatingRemovesTheCopiesAndTheLinksButNotTheGame()
    {
        using var scene = new Scene();
        var activator = new ProfileActivator(scene.Game, copyFiles: true);
        activator.Activate(scene.Overlay);

        activator.Deactivate();

        Assert.False(File.Exists(scene.InGame("winhttp.dll")));
        Assert.False(File.Exists(scene.InGame("doorstop_config.ini")));
        Assert.False(Directory.Exists(scene.InGame("BepInEx")));
        Assert.True(File.Exists(scene.InGame("valheim.exe")));
        Assert.True(File.Exists(System.IO.Path.Combine(scene.Overlay, "BepInEx", "plugins", "Mod.dll"))); // the profile survives
        Assert.Null(activator.ActiveOverlay);
    }

    [Fact]
    public void ACopyTheUserChangedIsLeftAloneWhenDeactivating()
    {
        using var scene = new Scene();
        var activator = new ProfileActivator(scene.Game, copyFiles: true);
        activator.Activate(scene.Overlay);
        File.WriteAllText(scene.InGame("doorstop_config.ini"), "edited by hand");

        activator.Deactivate();

        Assert.Equal("edited by hand", File.ReadAllText(scene.InGame("doorstop_config.ini")));
        Assert.False(File.Exists(scene.InGame("winhttp.dll")));
    }

    [Fact]
    public void ActivatingAnotherProfileSwapsTheCopies()
    {
        using var scene = new Scene();
        var other = System.IO.Path.Combine(scene.Dir.Path, "other");
        Directory.CreateDirectory(other);
        File.WriteAllText(System.IO.Path.Combine(other, "winhttp.dll"), "other loader");
        var activator = new ProfileActivator(scene.Game, copyFiles: true);

        activator.Activate(scene.Overlay);
        activator.Activate(other);

        Assert.Equal("other loader", File.ReadAllText(scene.InGame("winhttp.dll")));
        Assert.False(File.Exists(scene.InGame("doorstop_config.ini")));
        Assert.False(Directory.Exists(scene.InGame("BepInEx")));
    }

    [Fact]
    public void ARealFileInTheGameFolderStopsActivationBeforeAnythingIsCreated()
    {
        using var scene = new Scene();
        File.WriteAllText(scene.InGame("winhttp.dll"), "a manual install");

        Assert.Throws<ProfileActivationException>(() => new ProfileActivator(scene.Game, copyFiles: true).Activate(scene.Overlay));

        Assert.Equal("a manual install", File.ReadAllText(scene.InGame("winhttp.dll")));
        Assert.False(Directory.Exists(scene.InGame("BepInEx")));
        Assert.False(File.Exists(scene.InGame(ProfileActivator.LinkRecordFile)));
    }

    [Fact]
    public void ARecordWrittenBeforeCopiesExistedStillDeactivates()
    {
        using var scene = new Scene();
        Directory.CreateSymbolicLink(scene.InGame("BepInEx"), System.IO.Path.Combine(scene.Overlay, "BepInEx"));
        File.WriteAllText(scene.InGame(ProfileActivator.LinkRecordFile),
            JsonSerializer.Serialize(new { Overlay = scene.Overlay, Links = new[] { "BepInEx" } }));
        var activator = new ProfileActivator(scene.Game, copyFiles: true);

        Assert.Equal(scene.Overlay, activator.ActiveOverlay);
        activator.Deactivate();

        Assert.False(Directory.Exists(scene.InGame("BepInEx")));
        Assert.Null(activator.ActiveOverlay);
    }

    [Fact]
    public void WithoutCopyingFilesAreStillSymlinked()
    {
        using var scene = new Scene();

        new ProfileActivator(scene.Game, copyFiles: false).Activate(scene.Overlay);

        Assert.NotNull(new FileInfo(scene.InGame("winhttp.dll")).LinkTarget);
    }
}
