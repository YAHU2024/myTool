using System.Globalization;
using System.Text.RegularExpressions;
using Windows.Data.Text;

namespace QuickTranslate.Core;

internal enum ReadingTextKind { Prose, Cell, Code }

internal static partial class ReadingSelection
{
    [ThreadStatic] private static WordsSegmenter? _chinese;

    // A plain-text host has no document blocks. Only explicit line endings
    // separate paragraphs, regardless of how the control wraps them.
    internal static (int Start, int Length) Paragraph(string text, int index)
    {
        if ((uint)index >= (uint)text.Length)
            return default;
        int start = index, end = index;
        while (start > 0 && text[start - 1] is not ('\r' or '\n'))
            start--;
        while (end < text.Length && text[end] is not ('\r' or '\n'))
            end++;
        return (start, end - start);
    }

    // Keep offsets in UTF-16, the unit used by both WPF and Windows.Data.Text.
    internal static (int Start, int Length) Word(string text, int index, ReadingTextKind kind)
    {
        if ((uint)index >= (uint)text.Length)
            return default;

        if (IsHan(text[index]))
        {
            int start = index, end = index + 1;
            while (start > 0 && IsHan(text[start - 1]))
                start--;
            while (end < text.Length && IsHan(text[end]))
                end++;
            try
            {
                _chinese ??= new WordsSegmenter("zh-Hans");
                var token = _chinese.GetTokenAt(text[start..end], (uint)(index - start));
                if (token is not null && _chinese.ResolvedLanguage != "und")
                    return (start + (int)token.SourceTextSegment.StartPosition, (int)token.SourceTextSegment.Length);
            }
            catch (Exception ex) when (ex is ArgumentException or System.Runtime.InteropServices.COMException)
            {
                // Language resources are optional. Keep a selectable phrase offline.
            }
            return (start, end - start);
        }

        // Don't let a neighbouring Chinese phrase absorb a Latin word.
        int left = index, right = index + 1;
        while (left > 0 && !IsHan(text[left - 1]) && !char.IsWhiteSpace(text[left - 1]))
            left--;
        while (right < text.Length && !IsHan(text[right]) && !char.IsWhiteSpace(text[right]))
            right++;
        var chunk = text.AsSpan(left, right - left);
        var pattern = kind switch
        {
            ReadingTextKind.Code => Identifier(),
            ReadingTextKind.Cell => CellValue(),
            _ => Prose()
        };
        foreach (var match in pattern.EnumerateMatches(chunk))
        {
            if (match.Index <= index - left && index - left < match.Index + match.Length)
                return (left + match.Index, match.Length);
        }

        // Symbols and emoji should never be split into surrogate halves.
        var elements = StringInfo.GetTextElementEnumerator(text, left);
        while (elements.MoveNext())
        {
            var length = elements.GetTextElement().Length;
            if (elements.ElementIndex + length > index)
                return (elements.ElementIndex, length);
        }
        return default;
    }

    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    [GeneratedRegex(@"[\p{L}\p{M}\p{Nd}_]+")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"[\p{L}\p{M}\p{Nd}]+(?:['’\-][\p{L}\p{M}\p{Nd}]+)*")]
    private static partial Regex Prose();

    [GeneratedRegex(@"[+−\-]?\d+(?:,\d{3})*(?:[.\-:/]\d+)*[%％]?|[\p{L}\p{M}\p{Nd}_]+(?:['’\-][\p{L}\p{M}\p{Nd}_]+)*")]
    private static partial Regex CellValue();
}
