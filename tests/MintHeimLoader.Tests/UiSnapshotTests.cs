using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MintHeimLoader.App.Controls;
using MintHeimLoader.Core.Diagnostics;
using MintHeimLoader.Core.Profiles;
using MintHeimLoader.Core.Thunderstore;
using MintHeimLoader.App.ViewModels;
using MintHeimLoader.App.Views;

namespace MintHeimLoader.Tests;

/// <summary>One Avalonia application per process, shared by every UI test.</summary>
public static class HeadlessApp
{
    public static readonly Lazy<HeadlessUnitTestSession> Session =
        new(() => HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder)));
}

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<MintHeimLoader.App.App>()
        .WithInterFont()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Renders the real window to PNGs without touching the desktop. Set MINTHEIM_UI_SNAPSHOT_DIR to an output
/// folder (and MINTHEIM_SAMPLE_CATALOG to a downloaded package list for the Browse scenarios) to run.
/// These hit the network for icons and READMEs.
/// </summary>
public class UiSnapshotTests
{
    private static string? Output => Environment.GetEnvironmentVariable("MINTHEIM_UI_SNAPSHOT_DIR");
    private static string? Sample => Environment.GetEnvironmentVariable("MINTHEIM_SAMPLE_CATALOG");

    [Fact]
    public async Task RendersBrowseRowsAndDetailPanel()
    {
        if (Output is null || Sample is null || !File.Exists(Sample)) return;
        var output = Output;

        using var dir = new TempDir();
        var cache = System.IO.Path.Combine(dir.Path, "MintHeimLoader", "cache");
        Directory.CreateDirectory(cache);
        File.Copy(Sample, System.IO.Path.Combine(cache, "valheim-packages.json"));
        File.WriteAllText(System.IO.Path.Combine(cache, "valheim-packages.json.last-modified"),
            DateTimeOffset.UtcNow.ToString("R"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        await HeadlessApp.Session.Value.Dispatch<bool>(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1180, Height = 740 };
            window.Show();
            Directory.CreateDirectory(output);
            string Out(string name) => System.IO.Path.Combine(output, name);

            window.GetVisualDescendants().OfType<TabControl>().First().SelectedIndex = 1;
            Capture(window, Out("1-rows-loading.png"));

            await vm.InitializeAsync();
            await WaitFor(() => vm.Browse.Count(b => b.Icon is not null) >= 10);
            Capture(window, Out("2-rows.png"));

            // Open a mod the way a click does.
            vm.SearchText = "epic loot";
            vm.SelectedBrowseMod = vm.Browse.First(b => b.Package.Name == "EpicLoot");
            Assert.NotNull(vm.Detail);
            await WaitFor(() => !vm.Detail!.IsLoadingReadme);
            Assert.False(string.IsNullOrWhiteSpace(vm.Detail!.Markdown));
            Capture(window, Out("3-detail-epicloot.png"));

            // The panel survives list rebuilds (as happens after an install) and the mod stays selected.
            vm.ShowDeprecated = true;
            Assert.NotNull(vm.Detail);
            Assert.Equal("EpicLoot", vm.SelectedBrowseMod?.Package.Name);

            vm.SearchText = "jotunn";
            vm.SelectedBrowseMod = vm.Browse.First(b => b.Package.Name == "Jotunn");
            await WaitFor(() => !vm.Detail!.IsLoadingReadme);
            await WaitFor(() => false, 3000); // let README images arrive
            Capture(window, Out("4-detail-jotunn.png"));

            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>()
                .First(sv => sv.Content is StackPanel { Children.Count: > 3 });
            scroller.Offset = new Vector(0, 420);
            Capture(window, Out("4b-detail-jotunn-readme.png"));

            vm.Detail!.CloseCommand.Execute(null);
            Assert.False(vm.HasDetail);
            Capture(window, Out("5-closed.png"));
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RendersMarkdownSample()
    {
        if (Output is null) return;
        var output = Output;

        const string markdown = """
            # Heading one
            ## Heading two

            A paragraph with **bold**, *italic*, ~~strike~~, `inline code` and a [link](https://thunderstore.io).
            A soft line break follows, then a bare URL: https://example.com/page

            - First bullet
            - Second bullet with **bold**
              - Nested bullet
            1. Numbered one
            2. Numbered two

            > A quoted remark that
            > wraps over two lines.

            ```
            code block line 1
            code block line 2
            ```

            | Setting | Default |
            |---------|---------|
            | Speed   | 1.5     |
            | Loot    | on      |

            ![icon](https://ccdn.thunderstore.io/live/repository/icons/ebkr-r2modman-3.2.21.png)

            <p align="center"><img src="https://ccdn.thunderstore.io/live/repository/icons/ebkr-r2modman-3.2.21.png" width="64"></p>
            <br>Raw <b>HTML</b> text is flattened.

            ![broken](https://invalid.example.test/nope.png)
            [relative](docs/readme.md) and ![svg](https://img.shields.io/badge/a-b-green.svg)

            ---
            The end.
            """;

        using var dir = new TempDir();
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        await HeadlessApp.Session.Value.Dispatch<bool>(async () =>
        {
            var view = new MarkdownView { Markdown = markdown };
            var window = new Window
            {
                Width = 520, Height = 1500, Content = new ScrollViewer { Content = view, Margin = new Thickness(16) },
            };
            window.Show();
            await WaitFor(() => false, 4000); // images
            Directory.CreateDirectory(output);
            Capture(window, System.IO.Path.Combine(output, "6-markdown.png"));
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RendersSetupTab()
    {
        if (Output is null) return;
        var output = Output;

        using var dir = new TempDir();
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        var failing = SetupChecker.Evaluate(new SetupInputs(
            "/games/Valheim",
            new ProfileManifest { Name = "Default", Mods = [new() { FullName = "RandyKnapp-EpicLoot", Version = "0.15.6" }] },
            dir.Path, null, new LaunchOptionsLookup(true, null), null));

        var log = BepInExLog.Parse(
            "[Message:   BepInEx] BepInEx 5.4.2200 - valheim (1/1/2026)\n" +
            "[Info   :   BepInEx] Loading [Jotunn 2.20.0]\n" +
            "[Info   :   BepInEx] Loading [Epic Loot 0.15.6]\n" +
            "[Error  :   Epic Loot] Something went wrong while reading a config\n" +
            "[Message:   BepInEx] Chainloader startup complete\n",
            "/p/LogOutput.log", DateTimeOffset.UtcNow);
        var working = new SetupReport(
            [
                new("Valheim is installed", CheckState.Pass, "/games/Valheim"),
                new("BepInEx is in this profile", CheckState.Pass, "BepInEx 5.4.2200 is installed in 'Default'."),
                new("This profile is active in Valheim's folder", CheckState.Pass, "The profile is linked into Valheim's folder."),
                new("Steam launch option is set", CheckState.Pass, SetupChecker.RecommendedLaunchOption),
                new("Game started and reached the main menu", CheckState.Pass, "BepInEx 5.4.2200 loaded 2 plugins."),
            ],
            [new("RandyKnapp-EpicLoot", "EpicLoot", CheckState.Pass, "Loaded as \"Epic Loot\" 0.15.6.")],
            log);

        await HeadlessApp.Session.Value.Dispatch<bool>(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1180, Height = 780 };
            window.Show();
            Directory.CreateDirectory(output);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 0;
            await WaitFor(() => false, 300);
            Capture(window, System.IO.Path.Combine(output, "10-tabs-installed.png"));
            tabs.SelectedIndex = 2;

            // Activating the window re-runs the real checks; let that finish so it can't overwrite ours.
            await WaitFor(() => false, 500);

            vm.Setup.Apply(working);
            Assert.True(vm.Setup.HasPlugins);
            Assert.True(vm.Setup.HasProblems);
            Assert.Equal("Setup", vm.SetupTabHeader);
            Capture(window, System.IO.Path.Combine(output, "8-setup-working.png"));

            vm.Setup.Apply(failing);
            Assert.True(vm.Setup.IssueCount >= 2);
            Assert.Equal($"Setup ({vm.Setup.IssueCount})", vm.SetupTabHeader);
            Capture(window, System.IO.Path.Combine(output, "7-setup-failing.png"));

            // A launch that loaded BepInEx but hung before the menu, with the history that points at the culprit.
            var when = DateTimeOffset.Now.AddMinutes(-20);
            var stalledLog = BepInExLog.Parse(
                "[Message:   BepInEx] BepInEx 5.4.23.6 - valheim (1/1/2026)\n" +
                "[Info   :   BepInEx] Loading [PlantEverything 1.21.4] (advize.PlantEverything)\n" +
                "[Message:   BepInEx] Chainloader startup complete (1 loaded, 0 skipped, 0 failed)\n" +
                "[Info   : Unity Log] 11/24/2026 18:33:11: Fast load counter set to 1\n",
                "/p/LogOutput.log", when);
            List<LaunchRecord> history =
            [
                new("Modded", when, "5.4.23.6", ["PlantEverything"], LaunchOutcome.Stalled, 0),
                new("Default", when.AddMinutes(-5), "5.4.23.6", ["Jotunn", "Newtonsoft.Json Detector", "Epic Loot"], LaunchOutcome.ReachedMenu, 0),
            ];
            var stalled = SetupChecker.Evaluate(new SetupInputs(
                dir.Path, new ProfileManifest { Name = "Modded", Mods = [new() { FullName = "denikson-BepInExPack_Valheim", Version = "5.4.2360" }, new() { FullName = "Advize-PlantEverything", Version = "1.21.4" }] },
                dir.Path, null, new LaunchOptionsLookup(true, SetupChecker.NativeLaunchOption), stalledLog,
                LaunchMode.Native, history, GameRunning: false));
            vm.Setup.Apply(new SetupReport(
                [
                    new("Valheim is installed", CheckState.Pass, "/games/Valheim"),
                    new("BepInEx is in this profile", CheckState.Pass, "BepInEx 5.4.2360 is installed in 'Modded'."),
                    new("This profile is active in Valheim's folder", CheckState.Pass, "The profile is linked into Valheim's folder."),
                    new("Steam launch option is set", CheckState.Pass, SetupChecker.NativeLaunchOption),
                    stalled.Checks[4],
                ],
                [new("Advize-PlantEverything", "PlantEverything", CheckState.Warning,
                    "Loaded as \"PlantEverything\" 1.21.4, but the game then never reached the main menu, and this mod hasn't been in a launch that did.")],
                stalledLog, history));
            vm.Setup.GameLogFolder = dir.Path;
            vm.Setup.GameRunning = true;
            vm.Setup.ShowHangReport(new HangReportInfo("/r/hang.txt", when.AddMinutes(1),
                "Idle: the whole game is using only 2% of one core. It is waiting on something (a lock, the GPU, the disk or the network) rather than computing."));
            window.Height = 1300;
            await WaitFor(() => false, 300);
            Assert.Equal(CheckState.Warning, stalled.Checks[4].State);
            Capture(window, System.IO.Path.Combine(output, "9a-setup-top.png"));
            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Last();
            scroll.Offset = new Vector(0, 100000);
            await WaitFor(() => false, 200);
            Capture(window, System.IO.Path.Combine(output, "9b-setup-folders.png"));

            // Valheim not found: the failing check offers the button, and the folders card explains.
            vm.Setup.ShowGameFolder(null);
            vm.Setup.GameFolderMessage = "That doesn't look like a Valheim folder (/home/jackal/Documents). Pick the folder that contains valheim.x86_64, usually …/steamapps/common/Valheim.";
            vm.Setup.Apply(new SetupReport([SetupChecker.Evaluate(new SetupInputs(null, null, null, null, new LaunchOptionsLookup(true, null), null)).Checks[0]], [], null));
            await WaitFor(() => false, 200);
            Capture(window, System.IO.Path.Combine(output, "9c-setup-no-game.png"));
            scroll.Offset = new Vector(0, 100000);
            await WaitFor(() => false, 200);
            Capture(window, System.IO.Path.Combine(output, "9d-setup-no-game-folders.png"));
            scroll.Offset = default;
            Assert.Equal(["Advize-PlantEverything"], stalled.Checks[4].DisableMods);
            Assert.Contains("PlantEverything", stalled.Checks[4].Detail);
            Capture(window, System.IO.Path.Combine(output, "9-setup-stalled.png"));
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RendersImportDialogAndSidebar()
    {
        if (Output is null) return;
        var output = Output;

        using var dir = new TempDir();
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        var archive = new ProfileArchive(
            "Boss run",
            DateTimeOffset.Now.AddDays(-2),
            [
                new("denikson-BepInExPack_Valheim", "5.4.2360", true, true),
                new("ValheimModding-Jotunn", "2.30.2", true, true),
                new("RandyKnapp-EpicLoot", "0.15.6", true, false),
                new("Advize-PlantEverything", "1.21.4", false, false),
            ],
            ["randyknapp.mods.epicloot.cfg", "advize.PlantEverything.cfg"], 4096);
        string[] existing = ["Default", "Modded", "Boss run"];

        await HeadlessApp.Session.Value.Dispatch<bool>(async () =>
        {
            Directory.CreateDirectory(output);

            var main = new MainWindow { DataContext = new MainViewModel(), Width = 1180, Height = 740 };
            main.Show();
            await WaitFor(() => false, 500);
            Capture(main, System.IO.Path.Combine(output, "11-sidebar-export-import.png"));

            var mainVm = (MainViewModel)main.DataContext!;
            foreach (var name in existing) mainVm.Profiles.Add(name);
            mainVm.ActiveProfileName = "Modded";
            mainVm.Notice = "Can't delete 'Modded' because it's the active profile. Select another profile and click Activate (or click Deactivate), then delete it.";
            await WaitFor(() => false, 200);
            Capture(main, System.IO.Path.Combine(output, "11b-sidebar-notice.png"));

            var vm = new ImportProfileViewModel(archive, existing, "Modded");
            var dialog = new ImportProfileWindow { DataContext = vm };
            dialog.Show();
            await WaitFor(() => false, 300);
            Capture(dialog, System.IO.Path.Combine(output, "12-import-new.png"));

            vm.NewName = "Default"; // taken
            await WaitFor(() => false, 200);
            Assert.False(vm.CanImport);
            Capture(dialog, System.IO.Path.Combine(output, "13-import-name-taken.png"));

            vm.ReplaceExisting = true;
            await WaitFor(() => false, 200);
            Assert.True(vm.CanImport);
            Capture(dialog, System.IO.Path.Combine(output, "14-import-replace.png"));
            dialog.Close();

            // The dialog stays open and shows progress while it imports, then says how it went.
            var release = new TaskCompletionSource();
            IProgress<ImportProgress>? report = null;
            var running = new ImportProfileViewModel(archive, existing, "Modded", (_, progress, _) =>
            {
                report = progress;
                return release.Task.ContinueWith(_ => new ImportAttempt(new ImportResult(true, "Boss run (2)", 3, 2, ["Advize-PlantEverything 1.21.4: no longer on Thunderstore"], [])));
            });
            var runWindow = new ImportProfileWindow { DataContext = running };
            runWindow.Show();
            var task = running.ImportCommand.ExecuteAsync(null);
            await WaitFor(() => report is not null, 3000);
            report!.Report(new ImportProgress("Installing denikson-BepInExPack_Valheim (1/4)…", 0.225, 0, ModImportState.Installed));
            report.Report(new ImportProgress("Installing ValheimModding-Jotunn (2/4)…", 0.45, 1, ModImportState.Installed));
            report.Report(new ImportProgress("Installing RandyKnapp-EpicLoot (3/4)…", 0.55, 2, ModImportState.Downloading, 0.42));
            await WaitFor(() => running.Mods[2].State == ModImportState.Downloading, 3000);
            await WaitFor(() => false, 300);
            Capture(runWindow, System.IO.Path.Combine(output, "18-import-running.png"));

            report.Report(new ImportProgress("Installing Advize-PlantEverything (4/4)…", 0.9, 3, ModImportState.Failed));
            report.Report(new ImportProgress("Installing RandyKnapp-EpicLoot (3/4)…", 0.7, 2, ModImportState.Installed));
            await WaitFor(() => running.Mods[3].State == ModImportState.Failed && running.Mods[2].State == ModImportState.Installed, 3000);
            release.SetResult();
            await task;
            await WaitFor(() => false, 300);
            Capture(runWindow, System.IO.Path.Combine(output, "19-import-done.png"));

            var fail = true;
            var export = new ExportProfileViewModel(existing, "Modded",
                (_, _) => fail ? throw new IOException("No space left on device") : new ExportSummary(12, 5, 1),
                _ => Task.FromResult<string?>("/home/jackal/Documents/Modded.mhprofile"));
            var exportWindow = new ExportProfileWindow { DataContext = export };
            exportWindow.Show();
            await WaitFor(() => false, 300);
            Capture(exportWindow, System.IO.Path.Combine(output, "15-export-empty.png"));

            await export.BrowseCommand.ExecuteAsync(null);
            await export.ExportCommand.ExecuteAsync(null);
            await WaitFor(() => false, 200);
            Capture(exportWindow, System.IO.Path.Combine(output, "16-export-failed.png"));

            fail = false;
            await export.ExportCommand.ExecuteAsync(null);
            await WaitFor(() => false, 200);
            Capture(exportWindow, System.IO.Path.Combine(output, "17-export-done.png"));
            return true;
        }, CancellationToken.None);
    }

    /// <summary>The pictures in the README: a believable set-up built from real Thunderstore data.</summary>
    [Fact]
    public async Task RendersReadmeScreenshots()
    {
        if (Output is null || Sample is null || !File.Exists(Sample)) return;
        var output = System.IO.Path.Combine(Output, "readme");

        using var dir = new TempDir();
        var cache = System.IO.Path.Combine(dir.Path, "MintHeimLoader", "cache");
        Directory.CreateDirectory(cache);
        File.Copy(Sample, System.IO.Path.Combine(cache, "valheim-packages.json"));
        File.WriteAllText(System.IO.Path.Combine(cache, "valheim-packages.json.last-modified"),
            DateTimeOffset.UtcNow.ToString("R"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        // A Valheim folder with the native executable, so the app treats it as installed.
        var game = System.IO.Path.Combine(dir.Path, "Steam", "steamapps", "common", "Valheim");
        Directory.CreateDirectory(game);
        File.WriteAllText(System.IO.Path.Combine(game, "valheim.x86_64"), "");

        var store = new ProfileStore(System.IO.Path.Combine(dir.Path, "MintHeimLoader"));
        store.Create("Default");
        var main = store.Create("Boss run");
        store.Create("Vanilla plus");
        main.Mods =
        [
            new() { FullName = "denikson-BepInExPack_Valheim", Version = "5.4.2360", IsDependency = true },
            new() { FullName = "ValheimModding-JsonDotNET", Version = "13.0.4", IsDependency = true },
            new() { FullName = "ValheimModding-Jotunn", Version = "2.30.2", IsDependency = true },
            new() { FullName = "RandyKnapp-EpicLoot", Version = "0.16.0" },
            new() { FullName = "Advize-PlantEverything", Version = "1.21.2" },
            new() { FullName = "Smoothbrain-Backpacks", Version = "1.3.8" },
            new() { FullName = "Azumatt-AzuCraftyBoxes", Version = "1.8.19" },
        ];
        store.Save(main);
        new ProfileActivator(game).Activate(store.OverlayPath("Boss run"));

        var healthy = new SetupReport(
                [
                    new("Valheim is installed", CheckState.Pass, "~/.steam/steam/steamapps/common/Valheim"),
                    new("BepInEx is in this profile", CheckState.Pass, "BepInEx 5.4.2360 is installed in 'Boss run'."),
                    new("This profile is active in Valheim's folder", CheckState.Pass, "The profile is linked into Valheim's folder."),
                    new("Steam launch option is set", CheckState.Pass, SetupChecker.NativeLaunchOption),
                    new("Game started and reached the main menu", CheckState.Pass, "BepInEx 5.4.2360 loaded 4 plugins."),
                ],
                [],
                BepInExLog.Parse(
                    "[Message:   BepInEx] BepInEx 5.4.2360 - valheim (1/1/2026)\n" +
                    "[Info   :   BepInEx] Loading [Jotunn 2.30.2]\n" +
                    "[Info   :   BepInEx] Loading [Epic Loot 0.16.0]\n" +
                    "[Info   :   BepInEx] Loading [Backpacks 1.3.8]\n" +
                    "[Info   :   BepInEx] Loading [AzuCraftyBoxes 1.8.19]\n" +
                    "[Message:   BepInEx] Chainloader startup complete\n",
                    "/p/LogOutput.log", DateTimeOffset.UtcNow));

        await HeadlessApp.Session.Value.Dispatch<bool>(async () =>
        {
            Directory.CreateDirectory(output);
            string Out(string name) => System.IO.Path.Combine(output, name);

            var vm = new MainViewModel(autoDetectGame: () => game);
            var window = new MainWindow { DataContext = vm, Width = 1180, Height = 740 };
            window.Show();
            await vm.InitializeAsync();
            await WaitFor(() => vm.Installed.Count >= 7, 30000);
            await WaitFor(() => false, 500);

            // The folder is a temp one, so show a typical Steam path and a healthy checklist instead.
            vm.GameStatus = "~/.steam/steam/steamapps/common/Valheim";
            vm.Setup.Apply(healthy);
            var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 0;
            Capture(window, Out("installed.png"));

            tabs.SelectedIndex = 1;
            vm.SearchText = "epic loot";
            vm.SelectedBrowseMod = vm.Browse.First(b => b.Package.Name == "EpicLoot");
            await WaitFor(() => !vm.Detail!.IsLoadingReadme);
            await WaitFor(() => vm.Browse.Any(b => b.Icon is not null), 15000);
            await WaitFor(() => false, 2500);
            Capture(window, Out("browse.png"));

            // A mod that only exists on Hexium sits in the same list, tagged with where it comes from.
            vm.SearchText = "forge of potential";
            var hexiumMod = vm.Browse.FirstOrDefault(b => b.Package.Source == ModSource.Hexium);
            if (hexiumMod is not null)
            {
                vm.SelectedBrowseMod = hexiumMod;
                await WaitFor(() => !vm.Detail!.IsLoadingReadme);
                await WaitFor(() => false, 1500);
                Capture(window, Out("browse-hexium.png"));
            }

            tabs.SelectedIndex = 2;
            await WaitFor(() => false, 500);
            Capture(window, Out("setup.png"));
            return true;
        }, CancellationToken.None);
    }

    private static async Task WaitFor(Func<bool> condition, int timeoutMs = 20000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(100);
        }
    }

    private static void Capture(Window window, string path)
    {
        // Layout runs on one tick and the frame is drawn on the next, so a single tick captures stale content.
        for (var i = 0; i < 2; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
#pragma warning disable CS0618 // the replacement overload needs encoder options we don't care about
        window.CaptureRenderedFrame()!.Save(path);
#pragma warning restore CS0618
    }
}
