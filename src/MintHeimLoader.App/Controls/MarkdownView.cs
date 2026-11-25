using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MintHeimLoader.App.Services;
using AvControls = Avalonia.Controls.Controls;
using AvInline = Avalonia.Controls.Documents.Inline;

namespace MintHeimLoader.App.Controls;

/// <summary>
/// Renders Markdown (as found in Thunderstore READMEs) with native Avalonia controls: headings, paragraphs,
/// emphasis, links, lists, quotes, code, tables and images. Raw HTML is not rendered, except that
/// <c>&lt;img&gt;</c> and <c>&lt;br&gt;</c> are honoured because READMEs lean on them heavily.
/// </summary>
public sealed partial class MarkdownView : ContentControl
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    private const int MaxLength = 200_000;
    private static readonly double[] HeadingSizes = [26, 21, 18, 16, 15, 14];
    private static readonly FontFamily Mono = new("monospace");

    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables().UseEmphasisExtras().UseAutoLinks().Build();

    [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""'][^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImgTag();

    [GeneratedRegex(@"<br\s*/?>|</(p|div|h[1-6]|li|tr)>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex AnyTag();

    static MarkdownView() => MarkdownProperty.Changed.AddClassHandler<MarkdownView>((view, _) => view.Rebuild());

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    private readonly record struct Style(bool Bold = false, bool Italic = false, bool Strike = false);

    private void Rebuild()
    {
        var panel = new StackPanel { Spacing = 10 };

        if (!string.IsNullOrWhiteSpace(Markdown))
        {
            var text = Markdown.Length > MaxLength ? Markdown[..MaxLength] + "\n\n…" : Markdown;
            foreach (var block in Markdig.Markdown.Parse(text, Pipeline))
                RenderBlock(block, panel.Children);
        }

        Content = panel;
    }

    // ---- blocks --------------------------------------------------------------------------------

    private void RenderBlock(Block block, AvControls target)
    {
        switch (block)
        {
            case HeadingBlock heading:
                AddText(target, heading.Inline, HeadingSizes[Math.Clamp(heading.Level, 1, 6) - 1],
                    FontWeight.SemiBold, imagesAsText: true, topMargin: heading.Level <= 2 ? 6 : 2);
                break;

            case ParagraphBlock paragraph:
                AddText(target, paragraph.Inline, 14);
                break;

            case ListBlock list:
                target.Add(RenderList(list));
                break;

            case CodeBlock code:
                target.Add(new Border
                {
                    Background = Res("SurfaceHover", "#1D2535"),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 10),
                    Child = new TextBlock
                    {
                        Text = code.Lines.ToString().TrimEnd(),
                        FontFamily = Mono,
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap,
                    },
                });
                break;

            case QuoteBlock quote:
                var quoted = new StackPanel { Spacing = 6 };
                foreach (var child in quote) RenderBlock(child, quoted.Children);
                target.Add(new Border
                {
                    BorderBrush = Res("Mint", "#3DDC97"),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(12, 2, 0, 2),
                    Opacity = 0.85,
                    Child = quoted,
                });
                break;

            case ThematicBreakBlock:
                target.Add(new Border { Height = 1, Background = Res("Line", "#262F42"), Margin = new Thickness(0, 4) });
                break;

            case HtmlBlock html:
                RenderHtml(html.Lines.ToString(), target);
                break;

            case Table table:
                target.Add(RenderTable(table));
                break;

            case LeafBlock { Inline: not null } leaf:
                AddText(target, leaf.Inline, 14);
                break;

            case ContainerBlock container:
                foreach (var child in container) RenderBlock(child, target);
                break;
        }
    }

    private Control RenderList(ListBlock list)
    {
        var stack = new StackPanel { Spacing = 4, Margin = new Thickness(6, 0, 0, 0) };
        var number = int.TryParse(list.OrderedStart, out var start) ? start : 1;

        foreach (var item in list.OfType<ListItemBlock>())
        {
            var body = new StackPanel { Spacing = 4 };
            foreach (var child in item) RenderBlock(child, body.Children);

            var marker = new TextBlock
            {
                Text = list.IsOrdered ? $"{number++}." : "•",
                Foreground = Res("TextMuted", "#8793AB"),
                MinWidth = 16,
                Margin = new Thickness(0, 0, 6, 0),
            };

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            Grid.SetColumn(body, 1);
            row.Children.Add(marker);
            row.Children.Add(body);
            stack.Children.Add(row);
        }

        return stack;
    }

    private Control RenderTable(Table table)
    {
        var rows = table.OfType<TableRow>().ToList();
        var columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);

        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));

        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

            for (var c = 0; c < rows[r].Count; c++)
            {
                var content = new StackPanel { Spacing = 4 };
                foreach (var child in (TableCell)rows[r][c]) RenderBlock(child, content.Children);

                var cell = new Border
                {
                    Padding = new Thickness(8, 6),
                    BorderBrush = Res("Line", "#262F42"),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Background = rows[r].IsHeader ? Res("SurfaceHover", "#1D2535") : null,
                    Child = content,
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        return grid;
    }

    private void RenderHtml(string html, AvControls target)
    {
        var position = 0;
        foreach (Match img in ImgTag().Matches(html))
        {
            AddPlainText(target, html[position..img.Index]);
            target.Add(CreateImage(img.Groups[1].Value));
            position = img.Index + img.Length;
        }

        AddPlainText(target, html[position..]);
    }

    private static void AddPlainText(AvControls target, string html)
    {
        var text = WebUtility.HtmlDecode(AnyTag().Replace(BlockEnd().Replace(html, "\n"), "")).Trim();
        if (text.Length > 0)
            target.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21 });
    }

    // ---- inlines -------------------------------------------------------------------------------

    private void AddText(
        AvControls target, ContainerInline? inlines, double size,
        FontWeight weight = FontWeight.Normal, bool imagesAsText = false, double topMargin = 0)
    {
        if (inlines is null) return;

        TextBlock? current = null;
        var spans = new List<LinkSpan>();
        var length = 0; // characters added to `current` so far, as the text layout counts them

        TextBlock Text()
        {
            if (current is not null) return current;

            spans = [];
            length = 0;
            return current = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = size,
                FontWeight = weight,
                LineHeight = size * 1.5,
                Margin = new Thickness(0, topMargin, 0, 0),
            };
        }

        void Add(AvInline inline, int characters)
        {
            Text().Inlines!.Add(inline);
            length += characters;
        }

        void AddRun(string text, Style style) => Add(MakeRun(text, style), text.Length);

        void AddLink(string label, string? url, Style style)
        {
            // Relative links and in-page anchors can't go anywhere from here, so they stay plain text.
            if (!LinkOpener.IsWebUrl(url)) { AddRun(label, style); return; }

            var run = MakeRun(label, style);
            run.Foreground = Res("Mint", "#3DDC97");
            run.TextDecorations = TextDecorations.Underline;
            spans.Add(new LinkSpan(length, length + label.Length, url!));
            Add(run, label.Length);
        }

        void Flush()
        {
            if (current is { Inlines.Count: > 0 })
            {
                if (spans.Count > 0) WireLinks(current, spans);
                target.Add(current);
            }

            current = null;
        }

        void Walk(ContainerInline container, Style style)
        {
            foreach (var inline in container)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        AddRun(literal.Content.ToString(), style);
                        break;

                    case CodeInline code:
                        Add(new Run(code.Content)
                        {
                            FontFamily = Mono,
                            Background = Res("SurfaceHover", "#1D2535"),
                        }, code.Content.Length);
                        break;

                    case EmphasisInline emphasis:
                        Walk(emphasis, emphasis.DelimiterChar == '~'
                            ? style with { Strike = true }
                            : emphasis.DelimiterCount >= 2 ? style with { Bold = true } : style with { Italic = true });
                        break;

                    case LineBreakInline lineBreak:
                        if (lineBreak.IsHard) Add(new LineBreak(), 1); else AddRun(" ", style);
                        break;

                    case LinkInline { IsImage: true } image:
                        if (imagesAsText) { Walk(image, style); break; }
                        Flush();
                        target.Add(CreateImage(image.Url));
                        break;

                    case LinkInline link:
                        AddLink(PlainText(link), link.Url, style);
                        break;

                    case AutolinkInline auto:
                        AddLink(auto.Url, auto.Url, style);
                        break;

                    case HtmlInline html:
                        if (html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase))
                            Add(new LineBreak(), 1);
                        else if (!imagesAsText && ImgTag().Match(html.Tag) is { Success: true } img)
                        {
                            Flush();
                            target.Add(CreateImage(img.Groups[1].Value));
                        }
                        break;

                    case HtmlEntityInline entity:
                        AddRun(entity.Transcoded.ToString(), style);
                        break;

                    case ContainerInline other:
                        Walk(other, style);
                        break;
                }
            }
        }

        Walk(inlines, new Style());
        Flush();
    }

    private static Run MakeRun(string text, Style style)
    {
        var run = new Run(text);
        if (style.Bold) run.FontWeight = FontWeight.Bold;
        if (style.Italic) run.FontStyle = FontStyle.Italic;
        if (style.Strike) run.TextDecorations = TextDecorations.Strikethrough;
        return run;
    }

    private readonly record struct LinkSpan(int Start, int End, string Url);

    /// <summary>Makes the underlined link runs clickable by hit-testing the laid-out text.</summary>
    private static void WireLinks(TextBlock block, List<LinkSpan> spans)
    {
        string? UrlAt(Point point)
        {
            var hit = block.TextLayout.HitTestPoint(point);
            if (!hit.IsInside) return null;

            foreach (var span in spans)
                if (hit.TextPosition >= span.Start && hit.TextPosition < span.End) return span.Url;

            return null;
        }

        block.PointerMoved += (_, e) =>
            block.Cursor = UrlAt(e.GetPosition(block)) is null
                ? null
                : new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);

        block.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(block).Properties.IsLeftButtonPressed) return;
            if (UrlAt(e.GetPosition(block)) is not { } url) return;

            LinkOpener.Open(url);
            e.Handled = true;
        };
    }

    private static string PlainText(ContainerInline container) =>
        string.Concat(container.Select(i => i switch
        {
            LiteralInline literal => literal.Content.ToString(),
            CodeInline code => code.Content,
            ContainerInline nested => PlainText(nested),
            _ => "",
        }));

    private static Control CreateImage(string? url)
    {
        var image = new Image
        {
            Stretch = Stretch.Uniform,
            StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = HorizontalAlignment.Left,
            MaxHeight = 420,
        };

        var frame = new Border
        {
            CornerRadius = new CornerRadius(8),
            ClipToBounds = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            IsVisible = false, // stays hidden until the picture arrives, and forever if it can't be shown
            Child = image,
        };

        _ = Load();
        return frame;

        async Task Load()
        {
            var bitmap = await ImageCache.LoadAsync(url, 1024);
            if (bitmap is null) return;

            image.Source = bitmap;
            frame.IsVisible = true;
        }
    }

    private static IBrush Res(string key, string fallback) =>
        Application.Current is { } app
        && app.TryGetResource(key, app.ActualThemeVariant, out var value)
        && value is IBrush brush
            ? brush
            : Brush.Parse(fallback);
}
