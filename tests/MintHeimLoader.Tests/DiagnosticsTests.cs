using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Profiles;

namespace MintHeimLoader.Tests;

public class VdfAndLaunchOptionTests
{
    private const string LocalConfig = """
        "UserLocalConfigStore"
        {
        	"Software"
        	{
        		"Valve"
        		{
        			"Steam"
        			{
        				"apps"
        				{
        					"1091500"
        					{
        						"LaunchOptions"		"-other"
        					}
        					"892970"
        					{
        						"LastPlayed"		"1795568516"
        						"cloud"
        						{
        							"last_sync_state"		"synchronized"
        						}
        						"LaunchOptions"		"WINEDLLOVERRIDES=\"winhttp=n,b\" %command%"
        					}
        				}
        			}
        		}
        	}
        }
        """;

    [Fact]
    public void ReadsLaunchOptionsAndUnescapesQuotes() =>
        Assert.Equal("WINEDLLOVERRIDES=\"winhttp=n,b\" %command%", SteamLaunchOptions.Read(LocalConfig, "892970"));

    [Fact]
    public void ReturnsNullWhenTheGameHasNoLaunchOptionsOrIsAbsent()
    {
        var without = LocalConfig.Replace("\"LaunchOptions\"\t\t\"WINEDLLOVERRIDES=\\\"winhttp=n,b\\\" %command%\"", "");
        Assert.Null(SteamLaunchOptions.Read(without, "892970"));
        Assert.Null(SteamLaunchOptions.Read(LocalConfig, "999999"));
    }

    [Fact]
    public void KeysAreCaseInsensitiveAndCommentsAreSkipped()
    {
        const string text = "\"Root\" { // comment\n \"APPS\" { \"1\" { \"launchoptions\" \"x\" } } }";
        Assert.Equal("x", SteamLaunchOptions.Read(text, "1"));
    }

    [Theory]
    [InlineData("\"a\" {")]
    [InlineData("\"a\" \"b")]
    [InlineData("}")]
    [InlineData("\"lonely\"")]
    public void MalformedInputThrowsFormatException(string text) =>
        Assert.Throws<FormatException>(() => Vdf.Parse(text));

    [Fact]
    public void FindsOptionsAcrossSteamRootsAndAccounts()
    {
        using var dir = new TempDir();
        var root = System.IO.Path.Combine(dir.Path, "Steam");
        var empty = System.IO.Path.Combine(root, "userdata", "111", "config");
        var good = System.IO.Path.Combine(root, "userdata", "222", "config");
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(good);
        File.WriteAllText(System.IO.Path.Combine(empty, "localconfig.vdf"), "\"a\" { \"apps\" { \"892970\" { } } }");
        File.WriteAllText(System.IO.Path.Combine(good, "localconfig.vdf"), LocalConfig);

        var found = SteamLaunchOptions.Find("892970", [System.IO.Path.Combine(dir.Path, "missing"), root]);

        Assert.True(found.ConfigFound);
        Assert.Contains("winhttp=n,b", found.Options);
    }

    [Fact]
    public void ReportsConfigFoundButNoOptionsAndConfigMissing()
    {
        using var dir = new TempDir();
        var cfg = System.IO.Path.Combine(dir.Path, "userdata", "1", "config");
        Directory.CreateDirectory(cfg);
        File.WriteAllText(System.IO.Path.Combine(cfg, "localconfig.vdf"), "\"a\" { \"apps\" { } }");

        Assert.Equal(new LaunchOptionsLookup(true, null), SteamLaunchOptions.Find("892970", [dir.Path]));
        Assert.Equal(LaunchOptionsLookup.Unknown, SteamLaunchOptions.Find("892970", [System.IO.Path.Combine(dir.Path, "nope")]));
    }

    [Fact]
    public void ADamagedConfigDoesNotHideAGoodOne()
    {
        using var dir = new TempDir();
        foreach (var (user, content) in new[] { ("1", "\"broken\" {"), ("2", LocalConfig) })
        {
            var cfg = System.IO.Path.Combine(dir.Path, "userdata", user, "config");
            Directory.CreateDirectory(cfg);
            File.WriteAllText(System.IO.Path.Combine(cfg, "localconfig.vdf"), content);
        }

        Assert.NotNull(SteamLaunchOptions.Find("892970", [dir.Path]).Options);
    }
}

public class BepInExLogTests
{
    private const string GoodLog = """
        [Message:   BepInEx] BepInEx 5.4.2300.0 - valheim (24/11/2026 18:02:11)
        [Info   :   BepInEx] Running under Unity v2022.3.12f1
        [Message:   BepInEx] Preloader started
        [Info   :   BepInEx] 3 plugins to load
        [Info   :   BepInEx] Loading [Json.NET Detector 1.0.0]
        [Info   :   BepInEx] Loading [Jotunn 2.30.2]
        [Info   :   BepInEx] Loading [Epic Loot 0.15.6]
        [Message:   BepInEx] Chainloader startup complete
        """;

    [Fact]
    public void ParsesVersionGameAndLoadedPlugins()
    {
        var log = BepInExLog.Parse(GoodLog);

        Assert.Equal("5.4.2300.0", log.BepInExVersion);
        Assert.Equal("valheim", log.Game);
        Assert.Equal(["Json.NET Detector", "Jotunn", "Epic Loot"], log.Plugins.Select(p => p.Name));
        Assert.Equal("0.15.6", log.Plugins[2].Version);
        Assert.True(log.ChainloaderFinished);
        Assert.False(log.FatalError);
        Assert.Empty(log.Problems);
    }

    [Fact]
    public void CollectsErrorsAndMissingDependencyWarningsButNotNoise()
    {
        var log = BepInExLog.Parse("""
            [Message:   BepInEx] BepInEx 5.4.2300.0 - valheim (1/1/2026 00:00:00)
            [Warning: Unity Log] Something harmless
            [Warning:   BepInEx] Could not load [Fancy Mod 1.0.0] because it is missing the following dependencies: Jotunn
            [Error  :  EpicLoot] NullReferenceException: boom
              at EpicLoot.Foo () [0x00000]
            [Info   :   BepInEx] Loading [Jotunn 2.30.2]
            """);

        Assert.Equal(2, log.Problems.Count);
        Assert.Contains("missing the following dependencies", log.Problems[0]);
        Assert.StartsWith("[EpicLoot] NullReferenceException", log.Problems[1]);
        Assert.False(log.ChainloaderFinished);
    }

    [Fact]
    public void FatalErrorsAreFlagged() =>
        Assert.True(BepInExLog.Parse("[Fatal  :   BepInEx] Could not load preloader").FatalError);

    [Fact]
    public void ToleratesGarbageAndWindowsLineEndings()
    {
        var log = BepInExLog.Parse("garbage\r\n\r\n[Info   :   BepInEx] Loading [Jotunn 2.30.2]\r\n\0\0\0");

        Assert.Equal("Jotunn", Assert.Single(log.Plugins).Name);
    }

    [Fact]
    public void MissingFileGivesNullAndOpenFileIsReadable()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "LogOutput.log");
        Assert.Null(BepInExLog.Read(path));

        File.WriteAllText(path, GoodLog);
        using var writer = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite); // game still running
        Assert.Equal(3, BepInExLog.Read(path)!.Plugins.Count);
    }

    [Theory]
    [InlineData("EpicLoot", "Epic Loot")]
    [InlineData("Jotunn", "Jotunn")]
    [InlineData("ValheimPlus", "Valheim Plus Plugin")]
    public void MatchesPackageNamesToLoggedPluginNames(string package, string logged)
    {
        var log = BepInExLog.Parse($"[Info   :   BepInEx] Loading [{logged} 1.0.0]");

        Assert.Equal(logged, BepInExLog.MatchPackage(log, package)?.Name);
    }

    [Fact]
    public void DoesNotMatchUnrelatedOrTooShortNames()
    {
        var log = BepInExLog.Parse("[Info   :   BepInEx] Loading [Epic Loot 1.0.0]");

        Assert.Null(BepInExLog.MatchPackage(log, "Jotunn"));
        Assert.Null(BepInExLog.MatchPackage(log, "Ep"));
    }
}

public class SetupCheckerTests
{
    private sealed class Scene : IDisposable
    {
        public TempDir Dir { get; } = new();
        public ProfileStore Store { get; }
        public ModInstaller Installer { get; }
        public string Game { get; }
        public ProfileManifest Profile { get; }

        public Scene(bool withLoader = true, bool withMod = true)
        {
            Store = new ProfileStore(System.IO.Path.Combine(Dir.Path, "data"));
            Installer = new ModInstaller(Store);
            Game = System.IO.Path.Combine(Dir.Path, "Valheim");
            Directory.CreateDirectory(Game);
            Profile = Store.Create("Main");

            if (withLoader)
                Installer.Install(Profile, ModInstaller.LoaderPackage, "5.4.2300",
                    Dir.Zip("loader.zip",
                        ("manifest.json", "{}"),
                        ("BepInExPack_Valheim/winhttp.dll", "x"),
                        ("BepInExPack_Valheim/doorstop_config.ini", "x"),
                        ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "x")),
                    isDependency: true);

            if (withMod)
                Installer.Install(Profile, "RandyKnapp-EpicLoot", "0.15.6", Dir.Zip("epic.zip", ("EpicLoot.dll", "x")), false);
        }

        public string Overlay => Store.OverlayPath("Main");

        public SetupReport Run(
            string? activeOverlay = null, LaunchOptionsLookup? launch = null, LaunchLog? log = null,
            bool withGame = true) =>
            SetupChecker.Evaluate(new SetupInputs(
                withGame ? Game : null, Profile, Overlay, activeOverlay,
                launch ?? new LaunchOptionsLookup(true, SetupChecker.RecommendedLaunchOption), log));

        public void Dispose() => Dir.Dispose();
    }

    private static CheckState State(SetupReport report, int index) => report.Checks[index].State;

    private static LaunchLog GoodLog() => BepInExLog.Parse("""
        [Message:   BepInEx] BepInEx 5.4.2300.0 - valheim (24/11/2026 18:02:11)
        [Info   :   BepInEx] Loading [Epic Loot 0.15.6]
        [Message:   BepInEx] Chainloader startup complete
        """, "/x/LogOutput.log", DateTimeOffset.UtcNow);

    [Fact]
    public void EverythingPassesWhenSetUpAndLaunched()
    {
        using var scene = new Scene();
        new ProfileActivator(scene.Game).Activate(scene.Overlay);

        var report = scene.Run(new ProfileActivator(scene.Game).ActiveOverlay, log: GoodLog());

        Assert.All(report.Checks, c => Assert.Equal(CheckState.Pass, c.State));
        Assert.True(report.AllSetUp);
        Assert.Equal(0, report.IssueCount);
        var mod = Assert.Single(report.Mods);
        Assert.Equal(CheckState.Pass, mod.State);
        Assert.Contains("Epic Loot", mod.Detail);
    }

    [Fact]
    public void ReproducesTheRealWorldCaseProfileReadyButNotActiveAndNoLaunchOption()
    {
        using var scene = new Scene();

        var report = scene.Run(activeOverlay: null, launch: new LaunchOptionsLookup(true, null));

        Assert.Equal(CheckState.Pass, State(report, 0)); // game
        Assert.Equal(CheckState.Pass, State(report, 1)); // BepInEx in profile
        Assert.Equal(CheckState.Fail, State(report, 2)); // not active
        Assert.Contains("Activate", report.Checks[2].Fix);
        Assert.Equal(CheckState.Fail, State(report, 3)); // launch option
        Assert.Contains("WINEDLLOVERRIDES", report.Checks[3].Fix);
        Assert.Equal(CheckState.Unknown, State(report, 4)); // can't have started
        Assert.False(report.AllSetUp);
        Assert.Equal(2, report.IssueCount);
    }

    [Fact]
    public void FlagsAProfileWithoutBepInEx()
    {
        using var scene = new Scene(withLoader: false);

        var report = scene.Run();

        Assert.Equal(CheckState.Fail, State(report, 1));
        Assert.Contains("Install any mod", report.Checks[1].Fix);
    }

    [Fact]
    public void FlagsMissingBepInExFiles()
    {
        using var scene = new Scene();
        File.Delete(System.IO.Path.Combine(scene.Overlay, "winhttp.dll"));

        var report = scene.Run();

        Assert.Equal(CheckState.Fail, State(report, 1));
        Assert.Contains("winhttp.dll", report.Checks[1].Detail);
    }

    [Fact]
    public void FlagsAnotherActiveProfile()
    {
        using var scene = new Scene();
        var other = scene.Store.Create("Other");
        File.WriteAllText(System.IO.Path.Combine(scene.Store.OverlayPath("Other"), "x.txt"), "x");
        new ProfileActivator(scene.Game).Activate(scene.Store.OverlayPath("Other"));

        var report = scene.Run(new ProfileActivator(scene.Game).ActiveOverlay);

        Assert.Equal(CheckState.Fail, State(report, 2));
        Assert.Contains("Other", report.Checks[2].Detail);
    }

    [Fact]
    public void FlagsBrokenLinks()
    {
        using var scene = new Scene();
        var activator = new ProfileActivator(scene.Game);
        activator.Activate(scene.Overlay);
        File.Delete(System.IO.Path.Combine(scene.Game, "winhttp.dll")); // someone removed a link

        var report = scene.Run(activator.ActiveOverlay);

        Assert.Equal(CheckState.Fail, State(report, 2));
        Assert.Contains("winhttp.dll", report.Checks[2].Detail);
    }

    [Theory]
    [InlineData("-novid", CheckState.Fail)]
    [InlineData("WINEDLLOVERRIDES=\"winhttp=n,b\" %command%", CheckState.Pass)]
    [InlineData("WINEDLLOVERRIDES=\"winhttp=n,b\" %command% -windowed", CheckState.Pass)]
    [InlineData("WINEDLLOVERRIDES=\"winhttp=n,b\"", CheckState.Warning)]
    [InlineData("PROTON_LOG=1 WINEDLLOVERRIDES=\"winhttp=n,b\" %command%", CheckState.Pass)]
    [InlineData("", CheckState.Fail)]
    public void JudgesTheLaunchOption(string options, CheckState expected)
    {
        using var scene = new Scene();

        var report = scene.Run(launch: new LaunchOptionsLookup(true, options));

        Assert.Equal(expected, State(report, 3));
    }

    [Fact]
    public void LaunchOptionIsUnknownWhenSteamConfigCannotBeRead()
    {
        using var scene = new Scene();

        var report = scene.Run(launch: LaunchOptionsLookup.Unknown);

        Assert.Equal(CheckState.Unknown, State(report, 3));
        Assert.Contains("WINEDLLOVERRIDES", report.Checks[3].Fix);
    }

    [Fact]
    public void WithoutValheimOnlyTheFirstCheckFails()
    {
        using var scene = new Scene();

        var report = scene.Run(withGame: false);

        Assert.Equal(CheckState.Fail, State(report, 0));
        Assert.Equal(CheckState.Unknown, State(report, 2));
    }

    [Fact]
    public void ReportsALogWithoutBepInExStartingAndFatalErrors()
    {
        using var scene = new Scene();

        var noStart = scene.Run(log: BepInExLog.Parse("nothing useful here", "/x", DateTimeOffset.UtcNow));
        Assert.Equal(CheckState.Warning, State(noStart, 4));

        var fatal = scene.Run(log: BepInExLog.Parse("[Fatal  :   BepInEx] boom", "/x", DateTimeOffset.UtcNow));
        Assert.Equal(CheckState.Fail, State(fatal, 4));
    }

    [Fact]
    public void ModsNotFoundInTheLogAreUnknownNotFailed()
    {
        using var scene = new Scene();
        var log = BepInExLog.Parse("""
            [Message:   BepInEx] BepInEx 5.4.2300.0 - valheim (1/1/2026 00:00:00)
            [Info   :   BepInEx] Loading [Something Else 1.0.0]
            [Message:   BepInEx] Chainloader startup complete
            """, "/x", DateTimeOffset.UtcNow);

        var mod = Assert.Single(scene.Run(log: log).Mods);

        Assert.Equal(CheckState.Unknown, mod.State);
    }

    [Fact]
    public void DisabledModsAreReportedAsDisabled()
    {
        using var scene = new Scene();
        scene.Installer.SetEnabled(scene.Profile, scene.Profile.Find("RandyKnapp-EpicLoot")!, false);

        var mod = Assert.Single(scene.Run(log: GoodLog()).Mods);

        Assert.Equal("Disabled in this profile.", mod.Detail);
    }
}

public class NativeLinuxTests
{
    private static ModInstaller NewInstaller(TempDir dir, out ProfileStore store)
    {
        store = new ProfileStore(System.IO.Path.Combine(dir.Path, "data"));
        return new ModInstaller(store);
    }

    private static string NativeLoaderZip(TempDir dir) => dir.Zip("loader.zip",
        ("manifest.json", "{}"),
        ("BepInExPack_Valheim/start_game_bepinex.sh", "#!/bin/sh"),
        ("BepInExPack_Valheim/doorstop_libs/libdoorstop_x64.so", "x"),
        ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "x"));

    private static SetupReport RunNative(ProfileManifest profile, string overlay, string game, string? launch,
        string? active = null) =>
        SetupChecker.Evaluate(new SetupInputs(game, profile, overlay, active,
            new LaunchOptionsLookup(true, launch), null, LaunchMode.Native));

    [Fact]
    public void InstalledShellScriptsAreExecutable()
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var installer = NewInstaller(dir, out var store);
        var profile = store.Create("Main");

        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300", NativeLoaderZip(dir), true);

        Assert.True(ScriptPermissions.IsExecutable(System.IO.Path.Combine(store.OverlayPath("Main"), "start_game_bepinex.sh")));
    }

    [Fact]
    public void ActivatingRepairsScriptsFromEarlierInstalls()
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var overlay = System.IO.Path.Combine(dir.Path, "overlay");
        Directory.CreateDirectory(overlay);
        var script = System.IO.Path.Combine(overlay, "start_game_bepinex.sh");
        File.WriteAllText(script, "#!/bin/sh");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var game = System.IO.Path.Combine(dir.Path, "Valheim");
        Directory.CreateDirectory(game);

        new ProfileActivator(game).Activate(overlay);

        Assert.True(ScriptPermissions.IsExecutable(script));
    }

    [Fact]
    public void NativeSetupPassesWithTheScriptLaunchOption()
    {
        using var dir = new TempDir();
        var installer = NewInstaller(dir, out var store);
        var profile = store.Create("Main");
        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300", NativeLoaderZip(dir), true);
        var game = System.IO.Path.Combine(dir.Path, "Valheim");
        Directory.CreateDirectory(game);
        var overlay = store.OverlayPath("Main");
        new ProfileActivator(game).Activate(overlay);

        var report = RunNative(profile, overlay, game, SetupChecker.NativeLaunchOption, new ProfileActivator(game).ActiveOverlay);

        Assert.All(report.Checks.Take(4), c => Assert.Equal(CheckState.Pass, c.State));
    }

    [Fact]
    public void NativeSetupRejectsTheProtonLaunchOptionAndSaysWhy()
    {
        using var dir = new TempDir();
        var installer = NewInstaller(dir, out var store);
        var profile = store.Create("Main");
        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300", NativeLoaderZip(dir), true);

        var report = RunNative(profile, store.OverlayPath("Main"), dir.Path, SetupChecker.RecommendedLaunchOption);

        var check = report.Checks[3];
        Assert.Equal(CheckState.Fail, check.State);
        Assert.Contains("native Linux build", check.Detail);
        Assert.Equal(SetupChecker.NativeLaunchOption, check.Copy);
    }

    [Fact]
    public void NativeSetupFailsWhenNoLaunchOptionIsSet()
    {
        using var dir = new TempDir();
        var installer = NewInstaller(dir, out var store);
        var profile = store.Create("Main");
        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300", NativeLoaderZip(dir), true);

        var report = RunNative(profile, store.OverlayPath("Main"), dir.Path, null);

        Assert.Equal(CheckState.Fail, report.Checks[3].State);
        Assert.Contains("./start_game_bepinex.sh", report.Checks[3].Fix);
    }

    [Fact]
    public void NativeSetupFlagsANonExecutableScript()
    {
        if (OperatingSystem.IsWindows()) return;
        using var dir = new TempDir();
        var installer = NewInstaller(dir, out var store);
        var profile = store.Create("Main");
        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300", NativeLoaderZip(dir), true);
        var script = System.IO.Path.Combine(store.OverlayPath("Main"), "start_game_bepinex.sh");
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        var report = RunNative(profile, store.OverlayPath("Main"), dir.Path, SetupChecker.NativeLaunchOption);

        Assert.Equal(CheckState.Fail, report.Checks[1].State);
        Assert.Contains("executable", report.Checks[1].Detail);
    }

    [Fact]
    public void NativeSetupDoesNotDemandWinhttp()
    {
        using var dir = new TempDir();
        var installer = NewInstaller(dir, out var store);
        var profile = store.Create("Main");
        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300", NativeLoaderZip(dir), true);

        var report = RunNative(profile, store.OverlayPath("Main"), dir.Path, SetupChecker.NativeLaunchOption);

        Assert.Equal(CheckState.Pass, report.Checks[1].State);
    }

    private static string Steam(TempDir dir, string configVdf)
    {
        var root = System.IO.Path.Combine(dir.Path, "Steam");
        Directory.CreateDirectory(System.IO.Path.Combine(root, "config"));
        File.WriteAllText(System.IO.Path.Combine(root, "config", "config.vdf"), configVdf);
        return root;
    }

    private static string GameWithNativeBuild(TempDir dir)
    {
        var game = System.IO.Path.Combine(dir.Path, "Valheim");
        Directory.CreateDirectory(game);
        File.WriteAllText(System.IO.Path.Combine(game, "valheim.x86_64"), "");
        return game;
    }

    [Fact]
    public void NativeBuildWithoutAForcedCompatToolIsNative()
    {
        using var dir = new TempDir();
        var steam = Steam(dir, """
            "InstallConfigStore" { "Software" { "Valve" { "Steam" { "CompatToolMapping" { "0" { "name" "proton_experimental" } } } } } }
            """);

        Assert.Equal(LaunchMode.Native, LaunchModeDetector.Detect(GameWithNativeBuild(dir), "892970", [steam]));
    }

    [Fact]
    public void ForcingProtonForTheGameSwitchesToProton()
    {
        using var dir = new TempDir();
        var steam = Steam(dir, """
            "InstallConfigStore" { "Software" { "Valve" { "Steam" { "CompatToolMapping" { "892970" { "name" "proton_9" "config" "" } } } } } }
            """);

        Assert.Equal(LaunchMode.Proton, LaunchModeDetector.Detect(GameWithNativeBuild(dir), "892970", [steam]));
    }

    [Fact]
    public void WithoutANativeExecutableItIsProton()
    {
        using var dir = new TempDir();
        var game = System.IO.Path.Combine(dir.Path, "Valheim");
        Directory.CreateDirectory(game);
        File.WriteAllText(System.IO.Path.Combine(game, "valheim.exe"), "");

        Assert.Equal(LaunchMode.Proton, LaunchModeDetector.Detect(game, "892970", []));
    }

    [Fact]
    public void AnUnreadableSteamConfigFallsBackToNative()
    {
        using var dir = new TempDir();
        var steam = Steam(dir, "\"broken\" {");

        Assert.Equal(LaunchMode.Native, LaunchModeDetector.Detect(GameWithNativeBuild(dir), "892970", [steam]));
    }
}
