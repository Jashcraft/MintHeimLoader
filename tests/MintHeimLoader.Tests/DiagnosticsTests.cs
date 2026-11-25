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
        [Info   : Unity Log] 11/24/2026 18:02:15: Loading: Done, Total time: 4.2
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

public class LaunchHistoryTests
{
    private const string Header = """
        [Message:   BepInEx] BepInEx 5.4.2300.0 - valheim (24/11/2026 18:02:11)
        [Info   :   BepInEx] Loading [PlantEverything 1.21.4] (advize.PlantEverything)
        [Message:   BepInEx] Chainloader startup complete (1 loaded, 0 skipped, 0 failed)
        [Info   : Unity Log] 11/24/2026 18:33:11: Fast load counter set to 1
        """;

    private static readonly DateTimeOffset Now = new(2026, 11, 24, 19, 0, 0, TimeSpan.Zero);

    private static LaunchLog Stalled(DateTimeOffset? modified = null) =>
        BepInExLog.Parse(Header, "/x/LogOutput.log", modified ?? Now.AddMinutes(-10));

    private static LaunchLog Worked(string plugin = "Epic Loot") => BepInExLog.Parse($"""
        [Message:   BepInEx] BepInEx 5.4.2300.0 - valheim (24/11/2026 18:02:11)
        [Info   :   BepInEx] Loading [{plugin} 1.0.0]
        [Message:   BepInEx] Chainloader startup complete
        [Info   : Unity Log] 11/24/2026 18:28:50: Loading: Done, Total time: -5.16
        """, "/x/LogOutput.log", Now.AddHours(-1));

    [Fact]
    public void ParserNoticesTheMenuAndTheLaunchTime()
    {
        var worked = Worked();
        Assert.True(worked.ReachedMenu);
        Assert.Equal(new DateTime(2026, 11, 24, 18, 28, 50), worked.Started!.Value.LocalDateTime);
        Assert.False(Stalled().ReachedMenu);
    }

    [Fact]
    public void MusicMenuAlsoCountsAsTheMenu()
    {
        var log = BepInExLog.Parse("[Info   : Unity Log] 11/24/2026 18:29:01: Starting music menu\n");
        Assert.True(log.ReachedMenu);
    }

    [Fact]
    public void ClassifiesEachKindOfLaunch()
    {
        Assert.Equal(LaunchOutcome.ReachedMenu, LaunchHistory.Classify(Worked(), false, Now));
        Assert.Equal(LaunchOutcome.Stalled, LaunchHistory.Classify(Stalled(), false, Now));
        Assert.Equal(LaunchOutcome.Failed, LaunchHistory.Classify(BepInExLog.Parse("[Fatal  :   BepInEx] boom"), false, Now));
        Assert.Equal(LaunchOutcome.Failed, LaunchHistory.Classify(BepInExLog.Parse("[Message:   BepInEx] BepInEx 5.4 - valheim (x)"), false, Now));
    }

    [Fact]
    public void ARunningGameIsStillLoadingUntilItsLogGoesQuiet()
    {
        Assert.Equal(LaunchOutcome.Running, LaunchHistory.Classify(Stalled(Now.AddSeconds(-10)), true, Now));
        Assert.Equal(LaunchOutcome.Stalled, LaunchHistory.Classify(Stalled(Now.AddMinutes(-2)), true, Now));
    }

    [Fact]
    public void SuspectsAreModsNeverSeenInAWorkingLaunch()
    {
        var working = LaunchHistory.ToRecord("Default", Worked("Epic Loot"), LaunchOutcome.ReachedMenu);
        var bad = LaunchHistory.ToRecord("Modded", Stalled(), LaunchOutcome.Stalled);

        Assert.Equal(["PlantEverything"], LaunchHistory.Suspects([working], bad));
    }

    [Fact]
    public void SuspectsMatchNamesLooselyAndNeedABaseline()
    {
        var working = LaunchHistory.ToRecord("Default", Worked("PlantEverything"), LaunchOutcome.ReachedMenu);
        var bad = LaunchHistory.ToRecord("Modded", Stalled(), LaunchOutcome.Stalled);

        Assert.Empty(LaunchHistory.Suspects([working], bad));
        Assert.Empty(LaunchHistory.Suspects([], bad)); // nothing has ever worked: no basis to blame anyone
    }

    [Fact]
    public void StoreKeepsOneEntryPerLaunchAndUpdatesItsOutcome()
    {
        using var dir = new TempDir();
        var store = new LaunchHistoryStore(System.IO.Path.Combine(dir.Path, "history.json"));
        var started = Now.AddHours(-1);

        store.Add([new("Main", started, "5.4", ["A"], LaunchOutcome.Stalled, 0)]);
        store.Add([new("Main", started, "5.4", ["A"], LaunchOutcome.Stalled, 0)]);
        Assert.Single(store.Load());

        store.Add([new("Main", started, "5.4", ["A"], LaunchOutcome.ReachedMenu, 0)]);
        var all = store.Load();
        Assert.Single(all);
        Assert.Equal(LaunchOutcome.ReachedMenu, all[0].Outcome);
    }

    [Fact]
    public void StoreSkipsRunningLaunchesAndSurvivesADamagedFile()
    {
        using var dir = new TempDir();
        var path = System.IO.Path.Combine(dir.Path, "history.json");
        var store = new LaunchHistoryStore(path);

        store.Add([new("Main", Now, null, [], LaunchOutcome.Running, 0)]);
        Assert.Empty(store.Load());

        File.WriteAllText(path, "{ not json");
        Assert.Empty(store.Load());
        Assert.Single(store.Add([new("Main", Now, null, [], LaunchOutcome.Stalled, 0)]));
    }

    [Fact]
    public void StoreKeepsNewestFirstAndCapsItsSize()
    {
        using var dir = new TempDir();
        var store = new LaunchHistoryStore(System.IO.Path.Combine(dir.Path, "history.json"));

        var all = store.Add(Enumerable.Range(0, 60).Select(i =>
            new LaunchRecord("Main", Now.AddMinutes(i), null, [], LaunchOutcome.ReachedMenu, 0)));

        Assert.Equal(40, all.Count);
        Assert.Equal(Now.AddMinutes(59), all[0].Started);
    }

    [Fact]
    public void CheckerExplainsAStallAndNamesTheSuspect()
    {
        using var dir = new TempDir();
        var store = new ProfileStore(System.IO.Path.Combine(dir.Path, "data"));
        var installer = new ModInstaller(store);
        var profile = store.Create("Modded");
        installer.Install(profile, ModInstaller.LoaderPackage, "5.4.2300",
            dir.Zip("l.zip", ("manifest.json", "{}"), ("BepInExPack_Valheim/winhttp.dll", "x"),
                ("BepInExPack_Valheim/doorstop_config.ini", "x"),
                ("BepInExPack_Valheim/BepInEx/core/BepInEx.Preloader.dll", "x")), true);
        installer.Install(profile, "Advize-PlantEverything", "1.21.4", dir.Zip("p.zip", ("PlantEverything.dll", "x")), false);
        var working = LaunchHistory.ToRecord("Default", Worked("Epic Loot"), LaunchOutcome.ReachedMenu);

        var report = SetupChecker.Evaluate(new SetupInputs(
            dir.Path, profile, store.OverlayPath("Modded"), null,
            new LaunchOptionsLookup(true, SetupChecker.RecommendedLaunchOption), Stalled(),
            LaunchMode.Proton, [working], GameRunning: false, Now));

        var started = report.Checks[4];
        Assert.Equal(CheckState.Warning, started.State);
        Assert.Contains("never reached the main menu", started.Detail);
        Assert.Contains("PlantEverything", started.Detail);
        Assert.Contains("Disable PlantEverything", started.Fix);

        var mod = Assert.Single(report.Mods);
        Assert.Equal(CheckState.Warning, mod.State);
        Assert.Contains("never reached the main menu", mod.Detail);
    }

    [Fact]
    public void CheckerSaysItIsStillLoadingWhileTheGameRuns()
    {
        var report = SetupChecker.Evaluate(new SetupInputs(
            "/g", null, null, null, new LaunchOptionsLookup(true, SetupChecker.RecommendedLaunchOption),
            Stalled(Now.AddSeconds(-5)), LaunchMode.Proton, [], GameRunning: true, Now));

        Assert.Equal(CheckState.Unknown, report.Checks[4].State);
        Assert.Contains("is running", report.Checks[4].Detail);
    }

    [Theory]
    [InlineData("/media/x/Valheim/valheim.x86_64", true)]
    [InlineData("Z:\\steam\\Valheim\\valheim.exe", true)]
    [InlineData("/bin/bash\0-c\0echo valheim.x86_64 is mentioned", false)]
    [InlineData("./start_game_bepinex.sh\0reaper\0--\0/g/Valheim/valheim.x86_64", true)]
    [InlineData("/usr/bin/vim\0notes-valheim.exe.txt", false)]
    public void RecognisesTheGameProcessByFileName(string cmdline, bool expected) =>
        Assert.Equal(expected, MintHeimLoader.Core.Game.GameLocator.RunsValheim(cmdline));
}

public class RealLogFormatTests
{
    // Copied from a real BepInEx 5.4.23 log: plugin lines carry the plugin GUID after the bracket.
    private const string Real = """
        [Message:   BepInEx] BepInEx 5.4.23.6 - valheim (11/24/2026 17:08:56)
        [Info   :   BepInEx] 3 plugins to load
        [Info   :   BepInEx] Loading [Jotunn 2.30.2] (com.jotunn.jotunn)
        [Info   :   BepInEx] Loading [Newtonsoft.Json Detector 1.0.0] (com.ValheimModding.NewtonsoftJsonDetector)
        [Info   :   BepInEx] Loading [Epic Loot 0.15.6] (randyknapp.mods.epicloot)
        [Message:   BepInEx] Chainloader startup complete (3 loaded, 0 skipped, 0 failed)
        """;

    [Fact]
    public void ParsesPluginLinesWithTheirGuid()
    {
        var log = BepInExLog.Parse(Real);

        Assert.Equal(["Jotunn", "Newtonsoft.Json Detector", "Epic Loot"], log.Plugins.Select(p => p.Name));
        Assert.Equal("0.15.6", log.Plugins[2].Version);
        Assert.Equal("randyknapp.mods.epicloot", log.Plugins[2].Guid);
        Assert.True(log.ChainloaderFinished);
    }

    [Fact]
    public void StillParsesPluginLinesWithoutAGuid() =>
        Assert.Equal("Epic Loot", Assert.Single(BepInExLog.Parse("[Info   :   BepInEx] Loading [Epic Loot 0.15.6]").Plugins).Name);

    [Fact]
    public void MatchesAPackageByGuidWhenTheDisplayNamesDiffer()
    {
        var log = BepInExLog.Parse(Real);

        // Package "JsonDotNET" has no similar display name, but "Newtonsoft.Json" is not it either: no false match.
        Assert.Null(BepInExLog.MatchPackage(log, "JsonDotNET"));
        Assert.Equal("Epic Loot", BepInExLog.MatchPackage(log, "EpicLoot")?.Name);
        Assert.Equal("Jotunn", BepInExLog.MatchPackage(log, "Jotunn")?.Name);
    }
}

public class DisableSuspectTests
{
    private const string StalledText = """
        [Message:   BepInEx] BepInEx 5.4.23.6 - valheim (11/24/2026 17:08:56)
        [Info   :   BepInEx] Loading [PlantEverything 1.21.4] (advize.PlantEverything)
        [Message:   BepInEx] Chainloader startup complete (1 loaded, 0 skipped, 0 failed)
        [Info   : Unity Log] 11/24/2026 18:33:11: Fast load counter set to 1
        """;

    private static readonly DateTimeOffset Now = new(2026, 11, 25, 2, 0, 0, TimeSpan.Zero);

    private static SetupReport Run(bool pantEnabled)
    {
        var profile = new ProfileManifest
        {
            Name = "Modded",
            Mods =
            [
                new() { FullName = ModInstaller.LoaderPackage, Version = "5.4.2360" },
                new() { FullName = "Advize-PlantEverything", Version = "1.21.4", Enabled = pantEnabled },
            ],
        };
        var worked = new LaunchRecord("Default", Now.AddHours(-1), "5.4", ["Epic Loot"], LaunchOutcome.ReachedMenu, 0);

        return SetupChecker.Evaluate(new SetupInputs(
            "/g", profile, "/nowhere", null, new LaunchOptionsLookup(true, SetupChecker.RecommendedLaunchOption),
            BepInExLog.Parse(StalledText, "/x/LogOutput.log", Now.AddMinutes(-30)), LaunchMode.Proton, [worked], false, Now));
    }

    [Fact]
    public void OffersToDisableTheSuspectMod()
    {
        var check = Run(pantEnabled: true).Checks[4];

        Assert.Equal(["Advize-PlantEverything"], check.DisableMods);
        Assert.StartsWith("Disable PlantEverything", check.Fix);
    }

    [Fact]
    public void OffersNothingOnceTheSuspectIsAlreadyDisabled()
    {
        var check = Run(pantEnabled: false).Checks[4];

        Assert.Empty(check.DisableMods ?? []);
        Assert.Contains("already disabled", check.Fix);
    }
}
