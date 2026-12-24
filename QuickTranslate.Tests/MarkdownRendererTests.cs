using System.Windows.Controls;
using System.Windows.Documents;
using QuickTranslate.Helpers;
using Xunit;

namespace QuickTranslate.Tests;

public sealed class MarkdownRendererTests
{
    [Theory]
    [InlineData("GET /api/{id}/users/{userId}")]
    [InlineData("{name} 与 {key: value}")]
    [InlineData("2025~2026、版本 v1.0~v1.2")]
    [InlineData("x^2 + y^2，==标记== ++新增++ H~2~O")]
    public void LiteralMeaningSurvivesStreamingAndCommit(string source)
    {
        RunInSta(() =>
        {
            static string Read(FlowDocument doc) => new TextRange(doc.ContentStart, doc.ContentEnd).Text.TrimEnd();
            var stream = new StreamingMarkdownRenderer(16, 20000);
            Assert.True(stream.Update(source[..3]));
            Assert.True(stream.Update(source));
            Assert.Equal(source, Read(stream.Document));
            Assert.True(stream.Update(source + "\n\n"));
            Assert.Equal(source, Read(stream.Document));
            Assert.Equal(source, Read(MarkdownRenderer.RenderDetailed(source, isFinal: true).Document));
            return true;
        });
    }

    [Fact]
    public void StreamingFootnoteStaysLiteralUntilCompletedRender()
    {
        RunInSta(() =>
        {
            var stream = new StreamingMarkdownRenderer(16, 20000);
            var source = "参考[^7]\n\n";
            Assert.True(stream.Update(source));
            source += "[^7]: 说明\n\n";
            Assert.True(stream.Update(source));
            var doc = stream.Document;
            Assert.Equal(
                "参考[^7]\n[^7]: 说明",
                new TextRange(doc.ContentStart, doc.ContentEnd).Text.TrimEnd().ReplaceLineEndings("\n"));
            var completed = MarkdownRenderer.RenderDetailed(source, isFinal: true).Document;
            Assert.Equal(
                "参考[7]\n[7] 说明",
                new TextRange(completed.ContentStart, completed.ContentEnd).Text.TrimEnd().ReplaceLineEndings("\n"));
            return true;
        });
    }

    [Fact]
    public void PreservesSemanticMarkersAndEntityText()
    {
        RunInSta(() =>
        {
            const string source = "~~取消~~ **允许** a &lt; b &amp;&amp; c &gt; d\n\n- [x] OK\n- [ ] TODO\n\n5. Five\n6. Six\n\n参考[^3] ![](file:///x)\n\n[^3]: 说明";
            var result = MarkdownRenderer.RenderDetailed(source);
            var doc = result.Document;
            var text = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Assert.Contains("a < b && c > d", text);
            var spans = ((Paragraph)doc.Blocks.FirstBlock!).Inlines.OfType<Span>().ToArray();
            Assert.Equal(System.Windows.TextDecorations.Strikethrough, spans[0].TextDecorations);
            Assert.Equal(System.Windows.FontWeights.Normal, spans[0].FontWeight);
            Assert.Equal(System.Windows.FontWeights.Bold, spans[1].FontWeight);
            Assert.Contains("☑ OK", text);
            Assert.Contains("☐ TODO", text);
            Assert.Equal(5, doc.Blocks.OfType<System.Windows.Documents.List>().Last().StartIndex);
            Assert.Contains("参考[3] [图片]", text);
            Assert.Contains("[3] 说明", text);
            Assert.Equal(source, result.RawText);
            return true;
        });
    }

    [Fact]
    public void NestedListsBoundIndentationAndKeepFenceLanguagesCopyable()
    {
        RunInSta(() =>
        {
            var source = string.Join("\n", Enumerable.Range(0, 13).Select(i => new string(' ', 2 * i) + $"- item{i}"));
            string[] languages = ["math", "latex", "mermaid"];
            foreach (var language in languages)
                source += $"\n\n```{language}\n$x$\n```";
            var result = MarkdownRenderer.RenderDetailed(source, isFinal: true);
            var current = result.Document.Blocks.FirstBlock;
            double indent = 0;
            int depth = 0;
            while (current is System.Windows.Documents.List list)
            {
                depth++;
                indent += list.Margin.Left + list.Padding.Left;
                current = list.ListItems.FirstListItem!.Blocks.LastBlock;
            }
            Assert.Equal(13, depth);
            Assert.True(indent <= 120);
            Assert.Equal(languages, result.CodeBlocks.Select(code => code.Language));
            Assert.All(result.CodeBlocks, code => Assert.Equal("$x$", code.Code));
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_RendersCoreBlocksAndInlineFormatting()
    {
        const string markdown = """
            # Heading

            A **bold** and *italic* paragraph with `code`.

            > quoted

            - one
            - two

            ---
            """;

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown);
            Assert.False(result.UsedPlainTextFallback);
            Assert.Equal(markdown, result.RawText);
            Assert.Contains(result.Document.Blocks, block => block is Paragraph { FontWeight: { } weight } && weight == System.Windows.FontWeights.SemiBold);
            Assert.Contains(result.Document.Blocks, block => block is Section);
            Assert.Contains(result.Document.Blocks, block => block is System.Windows.Documents.List);
            Assert.Contains(result.Document.Blocks, block => block is BlockUIContainer);
            var text = new TextRange(result.Document.ContentStart, result.Document.ContentEnd).Text;
            Assert.Contains("Heading", text);
            Assert.Contains("bold", text);
            Assert.Contains("quoted", text);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_UsesTheStreamingConversationFontForBodyText()
    {
        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed("简体中文正文");
            Assert.Equal(MarkdownRenderer.ConversationFontFamilyName, result.Document.FontFamily.Source);
            Assert.Equal(MarkdownRenderer.ConversationFontSize, result.Document.FontSize);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_AllowsFollowUpBodyScale()
    {
        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed("# 标题\n\n正文", fontSize: MarkdownRenderer.AnalysisConversationFontSize);
            Assert.Equal(15, result.Document.FontSize);
            var heading = Assert.IsType<Paragraph>(result.Document.Blocks.First());
            Assert.Equal(20.25, heading.FontSize);
            return true;
        });
    }

    [Theory]
    [InlineData("$x$")]
    [InlineData("x")]
    public void SelectionKeepsEachCellAndCodeOnce(string value)
    {
        RunInSta(() =>
        {
            var source = $"前文\n\n| 项 | 值 |\n| --- | --- |\n| FOO | {value} |\n| BAR | 2 |\n\n```python\nprint(123)\n```\n\n后文";
            var doc = MarkdownRenderer.Render(source);
            var range = new TextRange(doc.ContentStart, doc.ContentEnd);
            var text = UI.MarkdownInteraction.SelectionWithFormulas(range) ?? range.Text;
            Assert.Equal($"前文\n项\t值\nFOO\t{value}\nBAR\t2\nprint(123)\n后文", text.ReplaceLineEndings("\n").TrimEnd());
            return true;
        });
    }

    [Fact]
    public void TableSelectionRespectsPartialTextRectanglesAndLiteralCode()
    {
        RunInSta(() =>
        {
            var doc = MarkdownRenderer.Render("| 项 | 值 |\n| :---: | ---: |\n| FOO | $x$ |\n| BAR | 2 |\n| 甲<br>乙 | `<br>` |\n| a\\|b | $|x|$ |");
            var grid = Assert.IsType<MarkdownTableView>(Assert.IsType<BlockUIContainer>(doc.Blocks.FirstBlock).Child);
            var rows = grid.Table.RowGroups[0].Rows;
            var selection = grid.Host.Selection;
            TextPointer Start(int i) => ((Run)((Paragraph)rows[i].Cells[0].Blocks.FirstBlock!).Inlines.FirstInline!).ContentStart;
            string Read() => (UI.MarkdownInteraction.SelectionWithFormulas(selection) ?? selection.Text).ReplaceLineEndings("\n");
            Assert.Equal(System.Windows.TextAlignment.Center, rows[0].Cells[0].TextAlignment);
            Assert.Equal(System.Windows.TextAlignment.Right, rows[1].Cells[1].TextAlignment);
            selection.Select(Start(1).GetPositionAtOffset(1), Start(1).GetPositionAtOffset(3));
            Assert.Equal("OO", Read());
            selection.Select(Start(1), Start(2).GetPositionAtOffset(2));
            Assert.Equal("FOO\nBAR", Read());
            selection.Select(Start(1), rows[1].Cells[1].Blocks.FirstBlock!.ContentEnd);
            Assert.Equal("FOO", Read());
            selection.Select(Start(1), rows[1].Cells[1].ElementEnd);
            Assert.Equal("FOO\t$x$", Read());
            grid.Host.SelectAll();
            Assert.Equal("项\t值\nFOO\t$x$\nBAR\t2\n甲\n乙\t<br>\na|b\t$|x|$", Read());
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_RendersPipeTable()
    {
        const string markdown = "| Name | Value |\n| --- | --- |\n| alpha | 1 |";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown);
            var table = Assert.IsType<MarkdownTableView>(Assert.IsType<BlockUIContainer>(Assert.Single(result.Document.Blocks)).Child).Table;
            Assert.Equal(2, table.Columns.Count);
            Assert.Equal(2, Assert.Single(table.RowGroups).Rows.Count);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_ExposesOriginalFencedCodeForIndependentCopy()
    {
        const string markdown = "```csharp\nConsole.WriteLine(\"hello\");\n```";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown);
            var code = Assert.Single(result.CodeBlocks);
            Assert.Equal("csharp", code.Language);
            Assert.Contains("Console.WriteLine", code.Code);
            var container = Assert.IsType<BlockUIContainer>(Assert.Single(result.Document.Blocks));
            var border = Assert.IsType<Border>(container.Child);
            Assert.Same(code, border.Tag);
            var panel = Assert.IsType<DockPanel>(border.Child);
            var header = Assert.IsType<Grid>(panel.Children[0]);
            var languageLabel = Assert.IsType<TextBlock>(header.Children[0]);
            Assert.Equal("csharp", languageLabel.Text);
            var copyButton = Assert.IsType<Button>(header.Children[1]);
            Assert.Equal("\u29C9", copyButton.Content);
            Assert.Same(code, copyButton.Tag);
            Assert.False(copyButton.Focusable);
            Assert.False(copyButton.IsTabStop);
            var codeHost = Assert.IsType<RichTextBox>(Assert.IsType<MarkdownScrollViewer>(panel.Children[1]).Content);
            Assert.True(codeHost.IsReadOnly);
            Assert.True(codeHost.Focusable);
            Assert.False(codeHost.IsTabStop);
            Assert.Equal(code.Code, new TextRange(codeHost.Document.ContentStart, codeHost.Document.ContentEnd).Text.TrimEnd('\r', '\n'));
            return true;
        });
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("http://example.com/a", true)]
    [InlineData("file:///c:/secret.txt", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("/relative", false)]
    public void IsSafeLink_AllowsOnlyAbsoluteHttpAndHttps(string value, bool expected)
    {
        Assert.Equal(expected, MarkdownRenderer.IsSafeLink(value, out _));
    }

    [Theory]
    [InlineData("https://example.org/page", true)]
    [InlineData("http://example.org/", true)]
    [InlineData("file:///C:/test", false)]
    [InlineData("relative", false)]
    public void NestedMarkdownHostsOpenOnlySafeLinksOnce(string address, bool allowed)
    {
        RunInSta(() =>
        {
            var link = new Hyperlink(new Run("示例"));
            var inner = new RichTextBox(new FlowDocument(new Paragraph(link)));
            var outer = new RichTextBox(new FlowDocument(new BlockUIContainer(inner)));
            var opened = new List<Uri>();
            UI.MarkdownInteraction.AttachActions(outer, opened.Add);
            UI.MarkdownInteraction.AttachActions(inner, opened.Add);
            var uri = new Uri(address, UriKind.RelativeOrAbsolute);
            var request = new System.Windows.Navigation.RequestNavigateEventArgs(uri, "")
            {
                RoutedEvent = Hyperlink.RequestNavigateEvent
            };
            link.RaiseEvent(request);
            Assert.True(request.Handled);
            if (allowed)
                Assert.Equal(uri, Assert.Single(opened));
            else
                Assert.Empty(opened);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_LeavesUnsafeLinkTextButDoesNotCreateHyperlink()
    {
        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed("[visible](file:///c:/secret.txt)");
            var paragraph = Assert.IsType<Paragraph>(Assert.Single(result.Document.Blocks));
            Assert.DoesNotContain(paragraph.Inlines, inline => inline is Hyperlink);
            Assert.Contains("visible", new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_DoesNotRenderImagesOrRawHtmlElements()
    {
        const string markdown = "before ![secret](https://example.com/image.png) after\n\n<script>alert(1)</script>";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown);
            Assert.DoesNotContain(result.Document.Blocks.OfType<BlockUIContainer>(), block => block.Child is Image);
            var text = new TextRange(result.Document.ContentStart, result.Document.ContentEnd).Text;
            Assert.Contains("secret", text);
            Assert.DoesNotContain("https://", text);
            Assert.Contains("alert(1)", text); // DisableHtml leaves raw HTML as inert text, never executable WPF content.
            return true;
        });
    }

    [Fact]
    public void TryRender_PreservesCompleteRawTextContract()
    {
        const string markdown = "full **source**";

        MarkdownRenderResult? result = null;
        var succeeded = RunInSta(() => MarkdownRenderer.TryRender(markdown, out result));

        Assert.True(succeeded);
        Assert.Equal(markdown, result!.RawText);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("# streaming head")]
    [InlineData("paragraph with **unfinished emphasis")]
    [InlineData("- first\n- second in progress")]
    [InlineData("[link text](https://example.com/incomplete")]
    public void TryRender_AcceptsIncompleteStreamingPrefixes(string markdown)
    {
        MarkdownRenderResult? result = null;
        var succeeded = RunInSta(() => MarkdownRenderer.TryRender(markdown, out result));

        Assert.True(succeeded);
        Assert.False(result!.UsedPlainTextFallback);
        Assert.Equal(markdown, result.RawText);
        Assert.NotEmpty(result.Document.Blocks);
    }

    [Fact]
    public void RenderDetailed_UnclosedStreamingFenceRemainsCopyable()
    {
        const string markdown = "```csharp\nConsole.WriteLine(\"streaming\");";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown);
            var code = Assert.Single(result.CodeBlocks);
            Assert.Equal("csharp", code.Language);
            Assert.Contains("Console.WriteLine", code.Code);
            var container = Assert.IsType<BlockUIContainer>(Assert.Single(result.Document.Blocks));
            var border = Assert.IsType<Border>(container.Child);
            var panel = Assert.IsType<DockPanel>(border.Child);
            var codeText = Assert.IsType<RichTextBox>(Assert.IsType<MarkdownScrollViewer>(panel.Children[1]).Content);
            Assert.Equal(
                code.Code,
                new TextRange(codeText.Document.ContentStart, codeText.Document.ContentEnd).Text.TrimEnd('\r', '\n'));
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_ClosedFenceAppliesSyntaxHighlighting()
    {
        const string markdown = "```csharp\nusing System;\nreturn true;\n```";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown);
            var container = Assert.IsType<BlockUIContainer>(Assert.Single(result.Document.Blocks));
            var border = Assert.IsType<Border>(container.Child);
            var panel = Assert.IsType<DockPanel>(border.Child);
            var codeText = Assert.IsType<RichTextBox>(Assert.IsType<MarkdownScrollViewer>(panel.Children[1]).Content);
            var paragraph = Assert.IsType<Paragraph>(Assert.Single(codeText.Document.Blocks));
            Assert.True(paragraph.Inlines.OfType<Run>().Count() > 1);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_FinalUnclosedFenceDoesNotSwallowPlainTextAsCode()
    {
        const string markdown = "before\n\n```\n普通文本\n## 标题";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown, isFinal: true);

            Assert.Contains(result.Document.Blocks, block => block is Paragraph paragraph &&
                new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text.Contains("普通文本"));
            Assert.DoesNotContain(result.Document.Blocks, block => block is BlockUIContainer);
            Assert.Equal(markdown, result.RawText);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_FinalNestedFenceCollisionKeepsFollowingProseOutOfCodeBlock()
    {
        const string markdown = "```markdown\n```python\nprint(\"Hello\")\n```\n```\n然后这些工具会自动高亮代码。\n## 后续标题";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown, isFinal: true);
            var documentText = new TextRange(result.Document.ContentStart, result.Document.ContentEnd).Text;

            Assert.Single(result.CodeBlocks);
            Assert.Single(result.Document.Blocks.OfType<BlockUIContainer>());
            Assert.Contains("然后这些工具会自动高亮代码。", documentText);
            Assert.Equal(markdown, result.RawText);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_NormalizesFenceInfoLanguageBeforeHighlighting()
    {
        const string markdown = "```python title=demo\ndef greet(name):\n    return name\n```";

        RunInSta(() =>
        {
            var result = MarkdownRenderer.RenderDetailed(markdown, isFinal: true);
            var code = Assert.Single(result.CodeBlocks);
            Assert.Equal("python", code.Language);
            var container = Assert.IsType<BlockUIContainer>(Assert.Single(result.Document.Blocks));
            var panel = Assert.IsType<DockPanel>(Assert.IsType<Border>(container.Child).Child);
            var codeText = Assert.IsType<RichTextBox>(Assert.IsType<MarkdownScrollViewer>(panel.Children[1]).Content);
            var paragraph = Assert.IsType<Paragraph>(Assert.Single(codeText.Document.Blocks));
            Assert.True(paragraph.Inlines.OfType<Run>().Count() > 1);
            return true;
        });
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("前言\n\n", "\n结束")]
    public void OversizedTablePreviewsCompleteRowsAndRetainsFullSource(string prefix, string suffix)
    {
        RunInSta(() =>
        {
            var header = "| 项 | 值 |\n| --- | ---: |\n";
            var rows = Enumerable.Range(1, 255).Select(i => $"| {i} | {new string('a', 90)} |\n").ToArray();
            var source = prefix + header + string.Concat(rows) + suffix;
            var preview = MarkdownRenderer.RenderDetailed(source);
            Assert.True(preview.IsCollapsed);
            Assert.Equal(215, preview.HiddenTableRows);
            Assert.Equal(prefix + header + string.Concat(rows.Take(40)).TrimEnd(), preview.DisplayedRawText);
            Assert.Equal(source, preview.RawText);
            var full = MarkdownRenderer.RenderDetailed(source, int.MaxValue);
            var view = Assert.IsType<MarkdownTableView>(full.Document.Blocks.OfType<BlockUIContainer>().Single().Child);
            Assert.Equal(256, view.Table.RowGroups[0].Rows.Count);
            Assert.Equal(source, full.DisplayedRawText);
            return true;
        });
    }

    [Fact]
    public void RenderDetailed_CollapsesOnlyAtCompleteTopLevelBlockBoundaries()
    {
        var firstBlock = new string('a', 40);
        var fencedCode = "```csharp\n" + new string('b', 80) + "\n```";
        var markdown = firstBlock + "\n\n" + fencedCode;

        var result = RunInSta(() => MarkdownRenderer.RenderDetailed(markdown, 50));

        Assert.True(result.IsCollapsed);
        Assert.Equal(firstBlock, result.DisplayedRawText);
        Assert.Equal(markdown, result.RawText);
        Assert.Empty(result.CodeBlocks);
    }

    [Fact]
    public void RenderDetailed_DoesNotTruncateAnOversizedFirstBlock()
    {
        var markdown = new string('a', 100);

        var result = RunInSta(() => MarkdownRenderer.RenderDetailed(markdown, 50));

        Assert.False(result.IsCollapsed);
        Assert.Equal(markdown, result.DisplayedRawText);
    }

    private static T RunInSta<T>(Func<T> action)
    {
        T? result = default;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception caught)
            {
                exception = caught;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (exception is not null)
            throw new Xunit.Sdk.XunitException(exception.ToString());
        return result!;
    }
}
