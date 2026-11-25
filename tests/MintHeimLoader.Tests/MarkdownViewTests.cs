using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MintHeimLoader.App.Controls;
using MintHeimLoader.App.Services;

namespace MintHeimLoader.Tests;

public class MarkdownViewTests
{
    private static Task<T> OnUi<T>(Func<Task<T>> work) =>
        HeadlessApp.Session.Value.Dispatch(work, CancellationToken.None);

    private static (Window Window, TextBlock Text) Show(string markdown)
    {
        var window = new Window { Width = 500, Height = 300, Content = new MarkdownView { Markdown = markdown } };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        return (window, window.GetVisualDescendants().OfType<TextBlock>().First());
    }

    /// <summary>Clicks the middle of the first occurrence of <paramref name="word"/> in the block.</summary>
    private static void ClickOn(Window window, TextBlock block, string word)
    {
        // A line break occupies one character position in the text layout.
        var flat = string.Concat(block.Inlines!.Select(i => i is Run run ? run.Text : "\n"));
        var start = flat.IndexOf(word, StringComparison.Ordinal);
        var rect = block.TextLayout.HitTestTextRange(start, word.Length).First();
        var point = block.TranslatePoint(rect.Center, window)!.Value;

        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    private static async Task<List<string>> ClicksAsync(string markdown, string word)
    {
        var opened = new List<string>();
        var original = LinkOpener.Launcher;
        LinkOpener.Launcher = opened.Add;
        try
        {
            await OnUi(() =>
            {
                var (window, text) = Show(markdown);
                ClickOn(window, text, word);
                return Task.FromResult(true);
            });
        }
        finally
        {
            LinkOpener.Launcher = original;
        }

        return opened;
    }

    [Fact]
    public async Task ClickingALinkOpensItsAddress() =>
        Assert.Equal(["https://thunderstore.io/"], await ClicksAsync("Visit [Thunderstore](https://thunderstore.io/) today", "Thunderstore"));

    [Fact]
    public async Task ClickingOrdinaryTextOpensNothing() =>
        Assert.Empty(await ClicksAsync("Visit [Thunderstore](https://thunderstore.io/) today", "today"));

    [Fact]
    public async Task OnlyTheLinkNotItsNeighboursAfterALineBreakIsClickable() =>
        Assert.Equal(["https://b.example/"], await ClicksAsync("first  \n[second](https://b.example/) third", "second"));

    [Theory]
    [InlineData("[evil](javascript:alert(1))")]
    [InlineData("[local](file:///etc/passwd)")]
    [InlineData("[relative](docs/readme.md)")]
    [InlineData("[anchor](#section)")]
    public async Task UnsafeOrUnreachableLinksAreNeverOpened(string markdown) =>
        Assert.Empty(await ClicksAsync(markdown, markdown[1..markdown.IndexOf(']')]));

    [Fact]
    public void OnlyWebAddressesAreWebUrls()
    {
        Assert.True(LinkOpener.IsWebUrl("https://thunderstore.io/c/valheim/"));
        Assert.True(LinkOpener.IsWebUrl("http://example.com"));
        Assert.False(LinkOpener.IsWebUrl("file:///etc/passwd"));
        Assert.False(LinkOpener.IsWebUrl("javascript:alert(1)"));
        Assert.False(LinkOpener.IsWebUrl("ftp://example.com/x"));
        Assert.False(LinkOpener.IsWebUrl("relative/path.md"));
        Assert.False(LinkOpener.IsWebUrl(null));
    }

    [Fact]
    public async Task RendersEmptyAndHostileInputWithoutThrowing()
    {
        await OnUi(() =>
        {
            foreach (var markdown in new[] { "", "   ", null, "<script>alert(1)</script>", "![](", "[](", "| a |\n|---|", "\u0000\u0001", new string('#', 5000) })
            {
                var view = new MarkdownView { Markdown = markdown };
                var window = new Window { Content = view };
                window.Show();
                Dispatcher.UIThread.RunJobs();
            }

            return Task.FromResult(true);
        });
    }
}
