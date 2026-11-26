using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MintHeimLoader.App.Converters;
using MintHeimLoader.App.ViewModels;
using MintHeimLoader.App.Views;

namespace MintHeimLoader.Tests;

public class ActiveProfileConverterTests
{
    private static object? Convert(params object?[] values) =>
        ActiveProfileConverter.Instance.Convert(values, typeof(bool), null, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public void MarksOnlyTheProfileWhoseNameMatches()
    {
        Assert.Equal(true, Convert("Modded", "Modded"));
        Assert.Equal(false, Convert("Default", "Modded"));
        Assert.Equal(false, Convert("modded", "Modded")); // profile names are exact
    }

    [Fact]
    public void NoneAndMissingValuesMarkNothing()
    {
        Assert.Equal(false, Convert("Default", "none"));
        Assert.Equal(false, Convert("", ""));
        Assert.Equal(false, Convert("Default", null));
        Assert.Equal(false, Convert("Default")); // a binding that hasn't resolved yet
    }
}

[Collection("DataRoot")]
public class ProfileListTests
{
    private static List<(string Name, bool Starred)> Rows(Window window) =>
        window.GetVisualDescendants().OfType<ListBoxItem>()
            .Select(item => (
                ((item.Content as string) ?? ""),
                item.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "★" && t.IsEffectivelyVisible)))
            .ToList();

    [Fact]
    public async Task OnlyTheActiveProfileGetsAStarAndItFollowsTheActiveProfile()
    {
        using var dir = new TempDir();
        var previous = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        Environment.SetEnvironmentVariable("XDG_DATA_HOME", dir.Path);
        try
        {
            await HeadlessApp.Session.Value.Dispatch<bool>(async () =>
            {
                var vm = new MainViewModel();
                foreach (var name in new[] { "Default", "Modded", "Boss run" }) vm.Profiles.Add(name);
                var window = new MainWindow { DataContext = vm, Width = 1180, Height = 740 };
                window.Show();
                await Settle();

                Assert.All(Rows(window), r => Assert.False(r.Starred)); // nothing active yet

                vm.ActiveProfileName = "Modded";
                await Settle();
                Assert.Equal([("Default", false), ("Modded", true), ("Boss run", false)], Rows(window));

                vm.ActiveProfileName = "Boss run";
                await Settle();
                Assert.Equal([("Default", false), ("Modded", false), ("Boss run", true)], Rows(window));

                vm.ActiveProfileName = "none";
                await Settle();
                Assert.All(Rows(window), r => Assert.False(r.Starred));
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", previous);
        }
    }

    private static async Task Settle()
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(50);
        }
    }
}
