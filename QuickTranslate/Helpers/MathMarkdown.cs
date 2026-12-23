using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace QuickTranslate.Helpers;

// Parse before Markdown escapes consume delimiters or TeX arguments.
// Markdig still owns code spans, fences, table cells, links and container nesting.
internal static class MathMarkdown
{
    internal static MarkdownPipeline CreatePipeline()
    {
        // Generic attributes consume API placeholders. Single ~ and ^ are common in prose.
        var builder = new MarkdownPipelineBuilder()
            .UsePipeTables()
            .UseAutoLinks()
            .UseTaskLists()
            .UseFootnotes()
            .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
            .DisableHtml();
        builder.InlineParsers.Insert(0, new FormulaInlineParser());
        builder.BlockParsers.Insert(0, new FormulaBlockParser());
        return builder.Build();
    }

    internal sealed class FormulaInline(string source, int delimiterLength, bool display, bool closed) : LeafInline
    {
        public string Source { get; } = source;
        public string? Tex => closed ? Source[delimiterLength..^delimiterLength].Trim() : null;
        public bool Display { get; } = display;
    }

    private sealed class FormulaInlineParser : InlineParser
    {
        public FormulaInlineParser() => OpeningCharacters = ['$', '\\'];

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            var text = slice.AsSpan();
            string close;
            if (text.StartsWith(@"\("))
                close = @"\)";
            else if (text.StartsWith(@"\["))
                close = @"\]";
            else if (text.StartsWith("$$"))
                close = "$$";
            else if (text[0] == '$' && text.Length > 1)
                close = "$";
            else
                return false;

            var end = FindClose(text, close);
            bool closed = end >= 0;
            if (close == "$")
            {
                // Avoid pairing currency amounts or shell variables across prose.
                if (closed && (end == 1 || char.IsWhiteSpace(text[1]) != char.IsWhiteSpace(text[end - 1]) ||
                    (end + 1 < text.Length && (char.IsAsciiLetterOrDigit(text[end + 1]) ||
                    (char.IsDigit(text[1]) && text[end + 1] is '\\' or '$')))))
                    return false;
                if (!closed && (char.IsWhiteSpace(text[1]) || text.IndexOfAny("\\{^_") < 0))
                    return false;
            }

            var length = closed ? end + close.Length : text.Length;
            var start = slice.Start;
            slice.Start += length;
            processor.Inline = new FormulaInline(text[..length].ToString(), close.Length, close is "$$" or @"\]", closed)
            {
                Span = new SourceSpan(processor.GetSourcePosition(start, out int line, out int column),
                    processor.GetSourcePosition(slice.Start - 1)),
                Line = line,
                Column = column
            };
            return true;
        }
    }

    private static int FindClose(ReadOnlySpan<char> text, string close)
    {
        for (int i = close.Length; i < text.Length; i++)
        {
            if (text[i..].StartsWith(close))
                return i;
            if (text[i] == '\\')
                i++;
            else if (close == "$" && text[i] is '\r' or '\n')
                return -1;
        }
        return -1;
    }

    internal static string? DisplayCloser(ReadOnlySpan<char> line)
    {
        if (line.StartsWith("$$"))
            return "$$";
        if (line.StartsWith(@"\["))
            return @"\]";
        return null;
    }

    internal sealed class FormulaBlock(BlockParser parser, string closer) : LeafBlock(parser)
    {
        public string Closer { get; } = closer;
        public bool Closed { get; set; }
        public int SuffixLength { get; set; }
    }

    private sealed class FormulaBlockParser : BlockParser
    {
        public FormulaBlockParser() => OpeningCharacters = ['$', '\\'];

        public override BlockState TryOpen(BlockProcessor processor)
        {
            var line = processor.Line.AsSpan();
            if (processor.IsCodeIndent || DisplayCloser(line) is not { } close)
                return BlockState.None;
            var end = FindClose(line, close);
            if (end >= 0 && !line[(end + 2)..].Trim().IsEmpty)
                return BlockState.None;

            processor.NewBlocks.Push(new FormulaBlock(this, close)
            {
                Closed = end >= 0,
                Column = processor.Column,
                Span = new SourceSpan(processor.Start, processor.Line.End)
            });
            return end >= 0 ? BlockState.Break : BlockState.Continue;
        }

        public override BlockState TryContinue(BlockProcessor processor, Block block)
        {
            var formula = (FormulaBlock)block;
            processor.GoToColumn(processor.ColumnBeforeIndent);
            block.UpdateSpanEnd(processor.Line.End);
            var line = processor.Line.AsSpan();
            var end = line.LastIndexOf(formula.Closer, StringComparison.Ordinal);
            formula.Closed = end >= 0;
            if (formula.Closed)
                formula.SuffixLength = line.Length - end - formula.Closer.Length;
            return formula.Closed ? BlockState.Break : BlockState.Continue;
        }
    }
}
