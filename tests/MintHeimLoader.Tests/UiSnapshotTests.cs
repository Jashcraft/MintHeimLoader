using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MintHeimLoader.App.Controls;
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
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
#pragma warning disable CS0618 // the replacement overload needs encoder options we don't care about
        window.CaptureRenderedFrame()!.Save(path);
#pragma warning restore CS0618
    }
}
