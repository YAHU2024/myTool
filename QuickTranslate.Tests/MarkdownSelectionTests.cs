using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using QuickTranslate.Core;
using QuickTranslate.Helpers;
using QuickTranslate.UI;
using Xunit;

namespace QuickTranslate.Tests;

public sealed class MarkdownSelectionTests
{
    [Theory]
    [InlineData("数据库", 1, "数据库")]
    [InlineData("中文QuickTranslate翻译", 5, "QuickTranslate")]
    [InlineData("don't stop", 3, "don't")]
    [InlineData("test，demo", 4, "，")]
    [InlineData("a👩‍💻b", 2, "👩‍💻")]
    [InlineData("cafe\u0301", 4, "cafe\u0301")]
    public void ProseSelectsWordsOrWholeGraphemes(string text, int index, string expected)
    {
        var span = ReadingSelection.Word(text, index, ReadingTextKind.Prose);
        Assert.Equal(expected, text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("进度 -1,234.50% 已完成", 9, "-1,234.50%")]
    [InlineData("2026-12-23", 6, "2026-12-23")]
    [InlineData("a_b.c", 2, "a_b")]
    public void CellsKeepNumericFieldsTogether(string text, int index, string expected)
    {
        var span = ReadingSelection.Word(text, index, ReadingTextKind.Cell);
        Assert.Equal(expected, text.Substring(span.Start, span.Length));
    }

    [Theory]
    [InlineData("first\r\nsecond paragraph\r\nlast", 10, "second paragraph")]
    [InlineData("first\nsecond", 6, "second")]
    [InlineData("first\rsecond", 0, "first")]
    [InlineData("  保留缩进和标点。", 5, "  保留缩进和标点。")]
    public void PlainTextParagraphStopsAtExplicitBreaks(string text, int index, string expected)
    {
        var span = ReadingSelection.Paragraph(text, index);
        Assert.Equal(expected, text.Substring(span.Start, span.Length));
    }

    [Fact]
    public Task DoubleClickCrossesEmphasisButStopsAtInlineCode() => StaDispatcher.RunAsync(() =>
    {
        var host = new RichTextBox { Document = MarkdownRenderer.Render("in**ter**face`user_name`end") };
        var paragraph = (Paragraph)host.Document.Blocks.FirstBlock!;
        var middle = (Run)paragraph.Inlines.OfType<Span>().Single().Inlines.FirstInline!;
        var code = paragraph.Inlines.OfType<Run>().Single(r => r.Text == "user_name");
        Assert.True(MarkdownSelection.Select(host, middle.ContentStart.GetPositionAtOffset(1, LogicalDirection.Forward), 2));
        Assert.Equal("interface", host.Selection.Text);
        Assert.True(MarkdownSelection.Select(host, code.ContentEnd.GetPositionAtOffset(-1, LogicalDirection.Backward), 2));
        Assert.Equal("user_name", host.Selection.Text);
        Assert.True(MarkdownSelection.Select(host, middle.ContentStart, 3));
        Assert.Equal("interfaceuser_nameend", host.Selection.Text);
        return Task.CompletedTask;
    });

    [Fact]
    public Task TripleClickSelectsWholeParagraphWithinEachHost() => StaDispatcher.RunAsync(async () =>
    {
        var source = new string('W', 65) + "\n\n| A | B |\n|---|---|\n| first<br>second | 2 |\n\n```python\na = 1\n    user_name = 22\nb = 3\n```";
        var host = new RichTextBox { Document = MarkdownRenderer.Render(source) };
        MarkdownInteraction.ConfigureSelectableHost(host, "test");
        var window = new Window { Content = host, Width = 360, Height = 450, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var paragraph = (Paragraph)host.Document.Blocks.FirstBlock!;
            var start = paragraph.ContentStart.GetInsertionPosition(LogicalDirection.Forward);
            var secondLine = start.GetLineStartPosition(1);
            Assert.NotNull(secondLine);
            Assert.True(MarkdownSelection.Select(host, secondLine, 3));
            Assert.Equal(new string('W', 65), host.Selection.Text);
            var containers = host.Document.Blocks.OfType<BlockUIContainer>().ToArray();
            var table = (MarkdownTableView)containers[0].Child;
            var cell = (Paragraph)table.Table.RowGroups[0].Rows[1].Cells[0].Blocks.FirstBlock!;
            foreach (var run in cell.Inlines.OfType<Run>())
            {
                Assert.True(MarkdownSelection.Select(table.Host, run.ContentStart, 3));
                Assert.Equal("first\nsecond", MarkdownInteraction.SelectionWithFormulas(table.Host.Selection)?.ReplaceLineEndings("\n"));
            }
            var panel = (DockPanel)((Border)containers[1].Child).Child;
            var code = (RichTextBox)panel.Children.OfType<MarkdownScrollViewer>().Single().Content;
            var token = ((Paragraph)code.Document.Blocks.FirstBlock!).Inlines.OfType<Run>().First(r => r.Text.Contains("user_name"));
            var hit = token.ContentStart.GetPositionAtOffset(token.Text.IndexOf("user_name", StringComparison.Ordinal) + 2);
            Assert.True(MarkdownSelection.Select(code, hit, 2, true));
            Assert.Equal("user_name", code.Selection.Text);
            Assert.True(MarkdownSelection.Select(code, hit, 3, true));
            Assert.Equal("a = 1\n    user_name = 22\nb = 3", code.Selection.Text.ReplaceLineEndings("\n"));
        }
        finally
        {
            window.Close();
        }
    });
}
