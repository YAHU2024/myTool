using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Markdig;
using QuickTranslate.Core;
using QuickTranslate.UI;
using Markdig.Extensions.Tables;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace QuickTranslate.Helpers;

internal sealed record MarkdownCodeBlock(string Code, string? Language);

/// <summary>
/// A rendered document that always retains the complete source text. On failure the document
/// contains that source as plain text, so callers never need to reconstruct or truncate it.
/// </summary>
internal sealed record MarkdownRenderResult(
    FlowDocument Document,
    string RawText,
    string DisplayedRawText,
    IReadOnlyList<MarkdownCodeBlock> CodeBlocks,
    bool IsCollapsed,
    bool UsedPlainTextFallback,
    Exception? Error,
    int HiddenTableRows = 0);

internal static class MarkdownRenderer
{
    // Keep the rendered result aligned with the streaming TextBox in FloatingWindow.xaml.
    internal const string ConversationFontFamilyName = "Microsoft YaHei UI";
    internal const double ConversationFontSize = 16;
    internal const double AnalysisConversationFontSize = 15;

    private static readonly MarkdownPipeline Pipeline = MathMarkdown.CreatePipeline();

    private static readonly Brush TextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)));
    private static readonly Brush MutedBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xB8, 0xB8, 0xB8)));
    private static readonly Brush LinkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x66, 0xA9, 0xFF)));
    private static readonly Brush CodeBackground = Freeze(new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24)));
    private static readonly Brush QuoteBackground = Freeze(new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x30)));
    private static readonly Brush BorderBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)));

    public const int DefaultMaxDisplayCharacters = 20_000;

    public static FlowDocument Render(string rawText) => RenderDetailed(rawText).Document;

    public static MarkdownRenderResult RenderDetailed(
        string rawText,
        int maxDisplayCharacters = DefaultMaxDisplayCharacters,
        double fontSize = ConversationFontSize,
        bool isFinal = false)
    {
        ArgumentNullException.ThrowIfNull(rawText);
        if (maxDisplayCharacters <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxDisplayCharacters));
        if (fontSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(fontSize));

        var markdown = Markdown.Parse(rawText, Pipeline);
        var displayedRawText = GetDisplayText(rawText, markdown, maxDisplayCharacters, out var hiddenRows);
        var document = CreateDocument(fontSize);
        var codeBlocks = new List<MarkdownCodeBlock>();
        var displayedMarkdown = displayedRawText.Length == rawText.Length
            ? markdown
            : Markdown.Parse(displayedRawText, Pipeline);
        AppendBlocks(displayedMarkdown, document.Blocks, codeBlocks, fontSize, isFinal);
        return new MarkdownRenderResult(
            document,
            rawText,
            displayedRawText,
            codeBlocks.AsReadOnly(),
            displayedRawText.Length != rawText.Length,
            false,
            null,
            hiddenRows);
    }

    public static bool TryRender(
        string rawText,
        out MarkdownRenderResult result,
        int maxDisplayCharacters = DefaultMaxDisplayCharacters,
        double fontSize = ConversationFontSize,
        bool isFinal = false)
    {
        ArgumentNullException.ThrowIfNull(rawText);
        try
        {
            result = RenderDetailed(rawText, maxDisplayCharacters, fontSize, isFinal);
            return true;
        }
        catch (Exception exception)
        {
            var fallback = CreateDocument(fontSize);
            fallback.Blocks.Add(new Paragraph(new Run(rawText)));
            result = new MarkdownRenderResult(
                fallback,
                rawText,
                rawText,
                Array.Empty<MarkdownCodeBlock>(),
                false,
                true,
                exception);
            return false;
        }
    }

    internal static bool IsSafeLink(string? url, out Uri? uri)
    {
        var valid = Uri.TryCreate(url, UriKind.Absolute, out uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        if (!valid)
            uri = null;
        return valid;
    }

    private static string GetDisplayText(string rawText, MarkdownDocument markdown, int maxDisplayCharacters, out int hiddenRows)
    {
        hiddenRows = 0;
        if (rawText.Length <= maxDisplayCharacters)
            return rawText;

        var finalEnd = -1;
        foreach (var block in markdown)
        {
            if (block.Span.End >= maxDisplayCharacters)
            {
                // Use the physical end of a complete row. Markdig row spans can omit
                // the final pipe, which matters for empty and escaped trailing fields.
                if (block is Markdig.Extensions.Tables.Table table)
                {
                    const int previewRows = 40;
                    for (int i = Math.Min(previewRows, table.Count - 1); i > 0; i--)
                    {
                        var end = rawText.IndexOfAny(['\r', '\n'], table[i].Span.End);
                        if (end <= 0 || end > maxDisplayCharacters)
                            continue;
                        hiddenRows = table.Count - i - 1;
                        return rawText[..end];
                    }
                }
                break;
            }
            finalEnd = block.Span.End;
        }

        // A single oversized first block cannot be folded without breaking Markdown syntax.
        return finalEnd < 0 ? rawText : rawText[..(finalEnd + 1)];
    }

    internal static FlowDocument CreateDocument(double fontSize) => new()
    {
        FontFamily = new FontFamily(ConversationFontFamilyName),
        FontSize = fontSize,
        Foreground = TextBrush,
        PagePadding = new Thickness(0),
        TextAlignment = TextAlignment.Left
    };

    internal static bool TryRenderBlocks(
        string rawText,
        double fontSize,
        bool isFinal,
        out IReadOnlyList<System.Windows.Documents.Block> blocks)
    {
        try
        {
            var markdown = Markdown.Parse(rawText, Pipeline);
            var document = CreateDocument(fontSize);
            var codeBlocks = new List<MarkdownCodeBlock>();
            AppendBlocks(markdown, document.Blocks, codeBlocks, fontSize, isFinal);
            var renderedBlocks = document.Blocks.ToList();
            document.Blocks.Clear();
            blocks = renderedBlocks;
            return true;
        }
        catch
        {
            blocks = Array.Empty<System.Windows.Documents.Block>();
            return false;
        }
    }

    private static void AppendBlocks(
        ContainerBlock source,
        BlockCollection target,
        List<MarkdownCodeBlock> codeBlocks,
        double fontSize,
        bool isFinal)
    {
        foreach (var block in source)
        {
            switch (block)
            {
                case MathMarkdown.FormulaBlock formula:
                    var sourceText = formula.Lines.ToString();
                    var formulaText = sourceText[..^formula.SuffixLength];
                    var tex = formula.Closed ? formulaText.Trim()[2..^2].Trim() : null;
                    target.Add(MathFormulaView.CreateBlock(formulaText, tex));
                    if (formula.SuffixLength > 0)
                        target.Add(new Paragraph(new Run(sourceText[^formula.SuffixLength..])) { Margin = new Thickness(0) });
                    break;
                case HeadingBlock heading:
                    target.Add(CreateHeading(heading, fontSize));
                    break;
                case ParagraphBlock paragraph:
                    target.Add(CreateParagraph(paragraph));
                    break;
                case FencedCodeBlock fenced:
                    if (isFinal && fenced.ClosingFencedCharCount == 0)
                    {
                        target.Add(CreateUnclosedFenceFallback(fenced));
                        break;
                    }

                    target.Add(CreateCodeBlock(
                        fenced,
                        fenced.Info?.ToString(),
                        codeBlocks,
                        fenced.ClosingFencedCharCount > 0));
                    break;
                case CodeBlock code:
                    target.Add(CreateCodeBlock(code, null, codeBlocks, false));
                    break;
                case ListBlock list:
                    target.Add(CreateList(list, codeBlocks, fontSize, isFinal));
                    break;
                case QuoteBlock quote:
                    target.Add(CreateQuote(quote, codeBlocks, fontSize, isFinal));
                    break;
                case ThematicBreakBlock:
                    target.Add(CreateThematicBreak());
                    break;
                case Markdig.Extensions.Tables.Table table:
                    target.Add(CreateTable(table, codeBlocks, fontSize, isFinal));
                    break;
                case Footnote note:
                    var section = new Section();
                    AppendBlocks(note, section.Blocks, codeBlocks, fontSize, isFinal);
                    if (section.Blocks.FirstBlock is not Paragraph first)
                    {
                        first = new Paragraph();
                        if (section.Blocks.FirstBlock is { } blockStart)
                            section.Blocks.InsertBefore(blockStart, first);
                        else
                            section.Blocks.Add(first);
                    }
                    var label = new Run(FootnoteLabel(note) + " ");
                    if (first.Inlines.FirstInline is { } inlineStart)
                        first.Inlines.InsertBefore(inlineStart, label);
                    else
                        first.Inlines.Add(label);
                    target.Add(section);
                    break;
                case LinkReferenceDefinitionGroup:
                    break;
                case ContainerBlock container:
                    AppendBlocks(container, target, codeBlocks, fontSize, isFinal);
                    break;
                case LeafBlock leaf when leaf.Inline is not null:
                    target.Add(CreateParagraph(leaf));
                    break;
                case LeafBlock leaf:
                    target.Add(new Paragraph(new Run(leaf.Lines.ToString())));
                    break;
            }
        }
    }

    private static string FootnoteLabel(Footnote note) => $"[{note.Label?.TrimStart('^') ?? note.Order.ToString()}]";

    private static Paragraph CreateHeading(HeadingBlock heading, double fontSize)
    {
        var paragraph = CreateParagraph(heading);
        paragraph.FontWeight = FontWeights.SemiBold;
        paragraph.FontSize = fontSize * (heading.Level switch
        {
            1 => 1.35,
            2 => 1.22,
            3 => 1.10,
            _ => 1.0
        });
        paragraph.Margin = new Thickness(0, heading.Level <= 2 ? 12 : 8, 0, 5);
        return paragraph;
    }

    private static Paragraph CreateParagraph(LeafBlock block)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, 7) };
        if (block.Inline is not null)
            AppendInlines(block.Inline.FirstChild, paragraph.Inlines, block.Parent is Markdig.Extensions.Tables.TableCell);
        return paragraph;
    }

    private static BlockUIContainer CreateCodeBlock(
        CodeBlock block,
        string? language,
        List<MarkdownCodeBlock> codeBlocks,
        bool allowHighlighting)
    {
        var code = block.Lines.ToString();
        var metadata = new MarkdownCodeBlock(
            code,
            string.IsNullOrWhiteSpace(language) ? null : language.Trim());
        codeBlocks.Add(metadata);

        var copyButton = new Button
        {
            Content = "\u29C9",
            Tag = metadata,
            ToolTip = "复制代码",
            Margin = new Thickness(0, 4, 4, 0),
            Focusable = false,
            IsTabStop = false,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        copyButton.SetResourceReference(FrameworkElement.StyleProperty, "IconToolbarButton");
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = metadata.Language ?? "代码",
            Foreground = MutedBrush,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            Margin = new Thickness(10, 8, 0, 0),
            VerticalAlignment = VerticalAlignment.Top
        });
        Grid.SetColumn(copyButton, 1);
        header.Children.Add(copyButton);
        DockPanel.SetDock(header, Dock.Top);
        var codeParagraph = new Paragraph
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Foreground = TextBrush,
            Margin = new Thickness(0)
        };
        if (!allowHighlighting || !CodeSyntaxHighlighter.TryHighlight(codeParagraph, code, metadata.Language))
            codeParagraph.Inlines.Add(new Run(code));
        var codeDocument = new FlowDocument(codeParagraph)
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Foreground = TextBrush,
            PagePadding = new Thickness(0)
        };
        var text = new RichTextBox
        {
            Document = codeDocument,
            IsReadOnly = true,
            IsUndoEnabled = false,
            IsReadOnlyCaretVisible = false,
            IsDocumentEnabled = false,
            Focusable = true,
            IsTabStop = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            SelectionBrush = new SolidColorBrush(Color.FromRgb(0x4D, 0xB6, 0xAC)),
            SelectionOpacity = 0.45
        };
        MarkdownSelection.Attach(text, code: true);
        var content = new DockPanel();
        content.Children.Add(header);
        var longest = code.Split('\n').Select(line => MeasureText(line.TrimEnd('\r'), text.Document.FontFamily, 13)).DefaultIfEmpty().Max();
        text.MinWidth = Math.Ceiling(longest) + 36;
        text.HorizontalAlignment = HorizontalAlignment.Left;
        content.Children.Add(new MarkdownScrollViewer { Content = text, HorizontalContentAlignment = HorizontalAlignment.Left });
        var border = new Border
        {
            Background = CodeBackground,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = content,
            Tag = metadata
        };
        return new BlockUIContainer(border) { Margin = new Thickness(0, 4, 0, 9) };
    }

    private static Paragraph CreateUnclosedFenceFallback(FencedCodeBlock block)
    {
        return new Paragraph(new Run(block.Lines.ToString()))
        {
            Margin = new Thickness(0, 2, 0, 7)
        };
    }

    private static System.Windows.Documents.List CreateList(
        ListBlock source,
        List<MarkdownCodeBlock> codeBlocks,
        double fontSize,
        bool isFinal)
    {
        var depth = ContainerDepth(source);
        var list = new System.Windows.Documents.List
        {
            StartIndex = source.IsOrdered && int.TryParse(source.OrderedStart, out var start) && start > 0 ? start : 1,
            MarkerStyle = source.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(depth switch { < 3 => 18, < 7 => 6, _ => 0 }, 2, 0, 7),
            Padding = new Thickness(depth < 7 ? 6 : 0, 0, 0, 0)
        };
        foreach (var child in source)
        {
            if (child is not ListItemBlock sourceItem)
                continue;
            var item = new ListItem { Margin = new Thickness(0, 1, 0, 2) };
            AppendBlocks(sourceItem, item.Blocks, codeBlocks, fontSize, isFinal);
            list.ListItems.Add(item);
        }
        return list;
    }

    private static int ContainerDepth(ContainerBlock block)
    {
        int depth = 0;
        for (var parent = block.Parent; parent is not null; parent = parent.Parent)
            if (parent is ListBlock or QuoteBlock)
                depth++;
        return depth;
    }

    private static Section CreateQuote(QuoteBlock quote, List<MarkdownCodeBlock> codeBlocks, double fontSize, bool isFinal)
    {
        var section = new Section
        {
            Background = QuoteBackground,
            Foreground = MutedBrush,
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = ContainerDepth(quote) switch
            {
                < 3 => new Thickness(10, 7, 8, 3),
                < 7 => new Thickness(5, 4, 2, 2),
                _ => new Thickness(0)
            },
            Margin = new Thickness(0, 4, 0, 8)
        };
        AppendBlocks(quote, section.Blocks, codeBlocks, fontSize, isFinal);
        return section;
    }

    private static BlockUIContainer CreateThematicBreak() => new(new Border
    {
        Height = 1,
        Background = BorderBrush,
        Margin = new Thickness(0, 8, 0, 8)
    });

    private static double MeasureText(string text, FontFamily family, double size) =>
        new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size, TextBrush, 1).WidthIncludingTrailingWhitespace;

    private static BlockUIContainer CreateTable(
        Markdig.Extensions.Tables.Table source,
        List<MarkdownCodeBlock> codeBlocks,
        double fontSize,
        bool isFinal)
    {
        var table = new System.Windows.Documents.Table
        {
            CellSpacing = 0,
            Margin = new Thickness(0)
        };
        var columnCount = source.OfType<Markdig.Extensions.Tables.TableRow>()
            .Select(row => row.Count)
            .DefaultIfEmpty(0)
            .Max();
        for (var index = 0; index < columnCount; index++)
            table.Columns.Add(new TableColumn());

        var widths = new double[columnCount];
        var minimums = new double[columnCount];
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        var view = new MarkdownTableView(table, widths, minimums, fontSize);
        AppendTableRows(source, view, codeBlocks, fontSize, isFinal, 0);
        return new BlockUIContainer(view)
        {
            Margin = new Thickness(0, 4, 0, 9)
        };
    }

    internal static bool TryUpdateTable(MarkdownTableView view, string fragment, int keepRows, int expectedRows, double fontSize)
    {
        try
        {
            var markdown = Markdown.Parse(fragment, Pipeline);
            if (markdown is not [Markdig.Extensions.Tables.Table table] ||
                table.Count != expectedRows + 1 ||
                table.Any(row => row is not Markdig.Extensions.Tables.TableRow cells || cells.Count != view.Table.Columns.Count))
                return false;

            var group = view.Table.RowGroups[0];
            using (view.Host.DeclareChangeBlock())
            {
                while (group.Rows.Count > keepRows)
                    group.Rows.RemoveAt(group.Rows.Count - 1);
                AppendTableRows(table, view, [], fontSize, false, 1);
            }
            view.InvalidateColumns();
            return true;
        }
        catch (Exception)
        {
            // The caller immediately rebuilds the complete tail or falls back to plain text.
            return false;
        }
    }

    private static void AppendTableRows(Markdig.Extensions.Tables.Table source, MarkdownTableView view,
        List<MarkdownCodeBlock> codeBlocks, double fontSize, bool isFinal, int skip)
    {
        var family = new FontFamily(ConversationFontFamilyName);
        foreach (var sourceRow in source.OfType<Markdig.Extensions.Tables.TableRow>().Skip(skip))
        {
            var row = new System.Windows.Documents.TableRow
            {
                FontWeight = sourceRow.IsHeader ? FontWeights.SemiBold : FontWeights.Normal,
                Background = sourceRow.IsHeader ? QuoteBackground : Brushes.Transparent
            };
            view.Table.RowGroups[0].Rows.Add(row);
            foreach (var sourceCell in sourceRow.OfType<Markdig.Extensions.Tables.TableCell>())
            {
                var index = row.Cells.Count;
                var alignment = index < source.ColumnDefinitions.Count ? source.ColumnDefinitions[index].Alignment : null;
                var cell = new System.Windows.Documents.TableCell
                {
                    TextAlignment = alignment switch
                    {
                        TableColumnAlign.Right => TextAlignment.Right,
                        TableColumnAlign.Center => TextAlignment.Center,
                        _ => TextAlignment.Left
                    },
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(7, 4, 7, 4)
                };
                AppendBlocks(sourceCell, cell.Blocks, codeBlocks, fontSize, isFinal);
                if (cell.Blocks.Count == 0)
                    cell.Blocks.Add(new Paragraph());
                row.Cells.Add(cell);
                var natural = 0d;
                var canWrap = true;
                foreach (var paragraph in cell.Blocks.OfType<Paragraph>())
                {
                    paragraph.Margin = new Thickness(0);
                    var line = 0d;
                    for (var pos = paragraph.ContentStart; pos.CompareTo(paragraph.ContentEnd) < 0;
                        pos = pos.GetNextContextPosition(LogicalDirection.Forward))
                    {
                        if (pos.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
                            line += MeasureText(pos.GetTextInRun(LogicalDirection.Forward), family, fontSize);
                        else if (pos.GetAdjacentElement(LogicalDirection.Forward) is MathFormulaView formula)
                        {
                            canWrap = false;
                            // TeX source length is a poor predictor for matrices and fractions.
                            line += 54;
                            formula.ImageReady += () => view.IncludeWidth(index, formula.ImageWidth!.Value + 22, false);
                        }
                        else if (pos.GetAdjacentElement(LogicalDirection.Forward) is LineBreak)
                            line = 0;
                        natural = Math.Max(natural, line);
                    }
                }
                view.IncludeWidth(index, natural + 22, canWrap);
            }
        }
    }

    private static void AppendInlines(Markdig.Syntax.Inlines.Inline? source, InlineCollection target, bool inCell = false)
    {
        for (var current = source; current is not null; current = current.NextSibling)
        {
            switch (current)
            {
                case MathMarkdown.FormulaInline formula:
                    target.Add(MathFormulaView.CreateInline(formula.Source, formula.Tex, formula.Display));
                    break;
                case LiteralInline literal when inCell && !literal.IsFirstCharacterEscaped && literal.Content.AsSpan().Contains('<'):
                    var pieces = System.Text.RegularExpressions.Regex.Split(literal.Content.ToString(), "(?i)<br ?/?>");
                    for (var i = 0; i < pieces.Length; i++)
                    {
                        if (i > 0)
                            target.Add(new LineBreak());
                        target.Add(new Run(pieces[i]));
                    }
                    break;
                case LiteralInline literal:
                    target.Add(new Run(literal.Content.ToString()));
                    break;
                case CodeInline code:
                    target.Add(new Run(code.Content)
                    {
                        Tag = ReadingTextKind.Code,
                        FontFamily = new FontFamily("Consolas"),
                        Background = CodeBackground,
                        Foreground = TextBrush
                    });
                    break;
                case EmphasisInline emphasis:
                    var span = new Span();
                    if (emphasis.DelimiterChar == '~' && emphasis.DelimiterCount == 2)
                        span.TextDecorations = TextDecorations.Strikethrough;
                    else
                    {
                        if (emphasis.DelimiterCount >= 2)
                            span.FontWeight = FontWeights.Bold;
                        if (emphasis.DelimiterCount % 2 == 1)
                            span.FontStyle = FontStyles.Italic;
                    }
                    AppendInlines(emphasis.FirstChild, span.Inlines, inCell);
                    target.Add(span);
                    break;
                case HtmlEntityInline entity:
                    target.Add(new Run(entity.Transcoded.ToString()));
                    break;
                case TaskList task:
                    target.Add(new Run(task.Checked ? "☑" : "☐"));
                    break;
                case FootnoteLink reference:
                    if (!reference.IsBackLink)
                        target.Add(new Run(FootnoteLabel(reference.Footnote)) { Foreground = MutedBrush });
                    break;
                case LinkInline link when link.IsImage:
                    if (link.FirstChild is null)
                        target.Add(new Run("[图片]"));
                    else if (link.Parent is LinkInline)
                        AppendInlines(link.FirstChild, target);
                    else
                        AppendLink(link, target);
                    break;
                case LinkInline link:
                    AppendLink(link, target);
                    break;
                case AutolinkInline autoLink:
                    AppendAutoLink(autoLink, target);
                    break;
                case LineBreakInline:
                    target.Add(new LineBreak());
                    break;
                case HtmlInline html:
                    target.Add(new Run(html.Tag));
                    break;
                case ContainerInline container:
                    AppendInlines(container.FirstChild, target);
                    break;
            }
        }
    }

    private static void AppendLink(LinkInline link, InlineCollection target)
    {
        var url = link.GetDynamicUrl is null ? link.Url : link.GetDynamicUrl();
        if (!IsSafeLink(url, out var uri))
        {
            AppendInlines(link.FirstChild, target);
            return;
        }

        var hyperlink = new Hyperlink { NavigateUri = uri, Foreground = LinkBrush };
        AppendInlines(link.FirstChild, hyperlink.Inlines);
        target.Add(hyperlink);
    }

    private static void AppendAutoLink(AutolinkInline link, InlineCollection target)
    {
        if (!IsSafeLink(link.Url, out var uri))
        {
            target.Add(new Run(link.Url));
            return;
        }

        target.Add(new Hyperlink(new Run(link.Url)) { NavigateUri = uri, Foreground = LinkBrush });
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
