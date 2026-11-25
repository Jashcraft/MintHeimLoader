using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MintHeimLoader.App.ViewModels;
using MintHeimLoader.App.Views;

namespace MintHeimLoader.Tests;

public class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<MintHeimLoader.App.App>()
        .WithInterFont()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Renders the real window to PNGs without touching the desktop. Set MINTHEIM_SAMPLE_CATALOG to a
/// package list and MINTHEIM_UI_SNAPSHOT_DIR to an output folder to run.
/// </summary>
public class UiSnapshotTests
{
    [Fact]
    public async Task RendersInstalledAndBrowseTabs()
    {
        var sample = Environment.GetEnvironmentVariable("MINTHEIM_SAMPLE_CATALOG");
        var output = Environment.GetEnvironmentVariable("MINTHEIM_UI_SNAPSHOT_DIR");
        if (sample is null || output is null || !File.Exists(sample)) return;

        using var dir = new TempDir();
        var cache = System.IO.Path.Combine(dir.Path, "MintHeimLoader", "cache");
        Directory.CreateDirectory(cache);
        File.Copy(sample, System.IO.Path.Combine(cache, "valheim-packages.json"));
        File.WriteAllText(System.IO.Path.Combine(cache, "valheim-packages.json.last-modified"),
            DateTimeOffset.UtcNow.ToString("R"));
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);

        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch<bool>(async () =>
        {
            var vm = new MainViewModel();
            var window = new MainWindow { DataContext = vm, Width = 1180, Height = 740 };
            window.Show();
            Directory.CreateDirectory(output);
            string Out(string name) => System.IO.Path.Combine(output, name);

            var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
            tabs.SelectedIndex = 1;
            Assert.True(vm.HasBrowseMessage); // "loading" until the catalog arrives
            Capture(window, Out("1-browse-loading.png"));

            await vm.InitializeAsync();
            Capture(window, Out("2-browse-default.png"));

            // Type like a user would: focus the search box and send key events, not set the property.
            var search = window.GetVisualDescendants().OfType<TextBox>()
                .First(t => t.PlaceholderText?.StartsWith("Search") == true);
            search.Focus();
            window.KeyTextInput("epic");
            Assert.Equal("epic", vm.SearchText);
            Assert.NotEmpty(vm.Browse);
            Capture(window, Out("3-browse-search.png"));

            vm.AuthorFilter = "RandyKnapp";
            Capture(window, Out("4-browse-author.png"));

            vm.SelectedSortIndex = 2; // most downloaded
            vm.SelectedCategory = "Misc";
            vm.SelectedInstalledIndex = 1;

            vm.ResetFiltersCommand.Execute(null);
            vm.SearchText = "zzzzqqqq";
            Capture(window, Out("5-browse-empty.png"));
            return true;
        }, CancellationToken.None);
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
