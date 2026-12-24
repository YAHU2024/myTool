using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using QuickTranslate.Core;

namespace QuickTranslate.UI;

internal static class MarkdownSelection
{
    internal static void Attach(RichTextBox host, bool code = false)
    {
        host.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount is not (2 or 3) || Keyboard.Modifiers != ModifierKeys.None ||
                e.OriginalSource is not Run run)
                return;

            // Preview also tunnels through the answer containing a table or code host.
            // Only the innermost document may handle its own text.
            for (DependencyObject? parent = run; parent is TextElement element; parent = element.Parent)
            {
                if (element is Hyperlink || element.Parent is FlowDocument doc && doc != host.Document)
                    return;
            }

            var position = host.GetPositionFromPoint(e.GetPosition(host), snapToText: false);
            if (position?.Paragraph is not { } paragraph || run.ContentStart.Paragraph != paragraph)
                return;
            e.Handled = Select(host, position, e.ClickCount, code);
        };
    }

    internal static bool Select(RichTextBox host, TextPointer position, int clicks, bool code = false)
    {
        if (position.Paragraph is not { } paragraph)
            return false;
        TextPointer start, end;
        if (clicks == 3)
        {
            // A cell and a fenced code block each own their own paragraph.
            start = paragraph.ContentStart;
            end = paragraph.ContentEnd;
        }
        else
        {
            var direction = position.LogicalDirection;
            var hit = position.GetPointerContext(direction) == TextPointerContext.Text
                ? position : position.GetNextContextPosition(direction);
            if (hit?.Parent is not Run run)
                return false;
            var index = run.ContentStart.GetOffsetToPosition(hit) - (direction == LogicalDirection.Backward ? 1 : 0);
            var kind = code || run.Tag is ReadingTextKind.Code ? ReadingTextKind.Code
                : paragraph.Parent is TableCell ? ReadingTextKind.Cell : ReadingTextKind.Prose;
            if (!TryWord(run, index, kind, out start, out end))
                return false;
        }
        if (start.CompareTo(end) >= 0)
            return false;
        host.Focus();
        host.Selection.Select(start, end);
        return true;
    }

    // Markdig emphasis and syntax highlighting split words into styled runs.
    // Map UTF-16 offsets back to their own runs, never across embedded controls.
    private static bool TryWord(Run hit, int index, ReadingTextKind kind, out TextPointer start, out TextPointer end)
    {
        start = end = hit.ContentStart;
        if ((uint)index >= (uint)hit.Text.Length)
            return false;

        var runs = new List<Run> { hit };
        var first = hit;
        while (Adjacent(first, LogicalDirection.Backward) is { } previous)
        {
            runs.Add(previous);
            index += previous.Text.Length;
            first = previous;
        }
        runs.Reverse();
        var last = hit;
        while (Adjacent(last, LogicalDirection.Forward) is { } next)
        {
            runs.Add(next);
            last = next;
        }
        var text = runs.Count == 1 ? hit.Text : string.Concat(runs.Select(r => r.Text));
        var word = ReadingSelection.Word(text, index, kind);
        if (word.Length == 0)
            return false;
        int offset = 0;
        foreach (var run in runs)
        {
            int limit = offset + run.Text.Length;
            if (offset <= word.Start && word.Start < limit)
                start = run.ContentStart.GetPositionAtOffset(word.Start - offset);
            if (word.Start + word.Length <= limit)
            {
                end = run.ContentStart.GetPositionAtOffset(word.Start + word.Length - offset);
                return true;
            }
            offset = limit;
        }
        return false;
    }

    private static Run? Adjacent(Run run, LogicalDirection direction)
    {
        var backward = direction == LogicalDirection.Backward;
        var text = run.Text;
        if (text.Length == 0 || char.IsWhiteSpace(backward ? text[0] : text[^1]))
            return null;
        var pointer = backward ? run.ElementStart : run.ElementEnd;
        while (pointer.GetAdjacentElement(direction) is Span and not Hyperlink)
            pointer = pointer.GetNextContextPosition(direction);
        if (pointer.GetAdjacentElement(direction) is not Run other ||
            !Equals(run.Tag, other.Tag) || other.Text.Length == 0 ||
            char.IsWhiteSpace(backward ? other.Text[^1] : other.Text[0]))
            return null;
        return other;
    }

    internal static void Attach(TextBox host)
    {
        host.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount is not (2 or 3) || !host.IsReadOnly || Keyboard.Modifiers != ModifierKeys.None)
                return;
            int index = host.GetCharacterIndexFromPoint(e.GetPosition(host), snapToText: false);
            if (index < 0 || index >= host.Text.Length)
                return;
            var (start, length) = e.ClickCount == 3
                ? ReadingSelection.Paragraph(host.Text, index)
                : ReadingSelection.Word(host.Text, index, ReadingTextKind.Prose);
            if (length <= 0)
                return;
            host.Focus();
            host.Select(start, length);
            e.Handled = true;
        };
    }
}
