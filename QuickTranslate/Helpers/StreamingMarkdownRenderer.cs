using System.Diagnostics;
using System.Text;
using System.Windows.Documents;

namespace QuickTranslate.Helpers;

internal sealed record StreamingMarkdownRenderStats(
    int FrameCount,
    double AverageRenderDurationMs,
    double MaxRenderDurationMs,
    long AllocatedBytes,
    long ParsedCharacters)
{
    public static StreamingMarkdownRenderStats Empty { get; } = new(0, 0, 0, 0, 0);
}

/// <summary>
/// Incrementally renders an append-only Markdown stream. Completed source blocks remain attached
/// to one FlowDocument; only the syntactically unsettled tail is parsed and replaced per update.
/// </summary>
internal sealed class StreamingMarkdownRenderer
{
    private readonly double _fontSize;
    private readonly int _maxDisplayCharacters;
    private readonly FlowDocument? _activeDocument;
    private readonly List<Block> _activeBlocks = [];
    private readonly StringBuilder _pendingSource = new();
    private string _rawText = string.Empty;
    private string _displayedRawText = string.Empty;
    private Run? _activePlainRun;
    private string? _activePlainText;
    private int _tableHeaderEnd;
    private int _tableRowEnd;
    private FootnoteLineState _footnoteLine = FootnoteLineState.LineStart;
    private int _footnoteIndent;
    internal int StableCharacterCount => CommittedCharacterCount + _tableRowEnd;
    private int _renderFrameCount;
    private double _totalRenderDurationMs;
    private double _maxRenderDurationMs;
    private long _allocatedBytes;

    private enum FootnoteLineState
    {
        LineStart,
        LeadingSpace,
        AfterBracket,
        InDefinition,
        AfterCloseBracket,
        Other
    }

    public StreamingMarkdownRenderer(
        double fontSize,
        int maxDisplayCharacters,
        bool separateActiveDocument = false)
    {
        if (fontSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(fontSize));
        if (maxDisplayCharacters <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxDisplayCharacters));

        _fontSize = fontSize;
        _maxDisplayCharacters = maxDisplayCharacters;
        Document = MarkdownRenderer.CreateDocument(fontSize);
        if (separateActiveDocument)
            _activeDocument = MarkdownRenderer.CreateDocument(fontSize);
    }

    public FlowDocument Document { get; }

    public FlowDocument? ActiveDocument => _activeDocument;

    public bool HasStableBlocks => Document.Blocks.Count > (_activeDocument is null ? _activeBlocks.Count : 0);

    public bool HasActiveBlocks => _activeBlocks.Count > 0;

    public bool HasActiveContent => HasActiveBlocks || !string.IsNullOrEmpty(_activePlainText);

    public string? ActivePlainText => _activePlainText;

    public bool IsCollapsed { get; private set; }

    internal int CommittedCharacterCount { get; private set; }

    internal int ActiveCharacterCount => _pendingSource.Length;

    internal long ParsedCharacterCount { get; private set; }

    public bool Update(string rawText)
    {
        ArgumentNullException.ThrowIfNull(rawText);

        var startedAt = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            return UpdateCore(rawText);
        }
        finally
        {
            var durationMs = Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;
            _renderFrameCount++;
            _totalRenderDurationMs += durationMs;
            _maxRenderDurationMs = Math.Max(_maxRenderDurationMs, durationMs);
            _allocatedBytes += Math.Max(0, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        }
    }

    internal StreamingMarkdownRenderStats GetStats() => new(
        _renderFrameCount,
        _renderFrameCount == 0 ? 0 : _totalRenderDurationMs / _renderFrameCount,
        _maxRenderDurationMs,
        _allocatedBytes,
        ParsedCharacterCount);

    private bool UpdateCore(string rawText)
    {

        if (!rawText.StartsWith(_rawText, StringComparison.Ordinal))
            Reset();

        _rawText = rawText;
        var displayedRawText = GetDisplayedRawText(rawText);
        if (displayedRawText == _displayedRawText)
            return true;

        if (!displayedRawText.StartsWith(_displayedRawText, StringComparison.Ordinal))
        {
            ResetDocumentState();
            ResetFootnoteLine();
        }

        var appended = displayedRawText[_displayedRawText.Length..];
        var candidateTail = _pendingSource.Append(appended).ToString();
        // Footnote references resolve when a definition line arrives. Rebuild the visible
        // document once at that point; later chunks keep committing incrementally.
        if (CompletesFootnoteDefinition(appended))
        {
            ResetDocumentState();
            candidateTail = displayedRawText;
        }
        var commitLength = FindStablePrefixLength(candidateTail);
        var stableSource = candidateTail[..commitLength];
        var activeSource = candidateTail[commitLength..];

        if (commitLength == 0 && TryAppendTable(activeSource))
        {
            CommitSourceState(activeSource, displayedRawText, 0);
            return true;
        }

        if (stableSource.Length == 0 &&
            (_activePlainRun is not null || _activePlainText is not null) &&
            IsSimplePlainTextTail(activeSource))
        {
            if (_activePlainRun is not null)
                _activePlainRun.Text = activeSource;
            else
                _activePlainText = activeSource;
            CommitSourceState(activeSource, displayedRawText, stableCharacterCount: 0);
            return true;
        }

        if (!TryRenderFragment(stableSource, isFinal: true, out var stableBlocks))
        {
            return false;
        }

        IReadOnlyList<Block> activeBlocks;
        Run? activePlainRun = null;
        string? activePlainText = null;
        if (IsSimplePlainTextTail(activeSource) && _activeDocument is null)
        {
            activePlainRun = new Run(activeSource);
            activeBlocks = [new Paragraph(activePlainRun) { Margin = new System.Windows.Thickness(0, 2, 0, 7) }];
        }
        else if (IsSimplePlainTextTail(activeSource))
        {
            activePlainText = activeSource;
            activeBlocks = Array.Empty<Block>();
        }
        else if (!TryRenderFragment(activeSource, isFinal: false, out activeBlocks))
        {
            return false;
        }

        RemoveActiveBlocks();
        foreach (var block in stableBlocks)
            Document.Blocks.Add(block);
        var activeTarget = _activeDocument?.Blocks ?? Document.Blocks;
        foreach (var block in activeBlocks)
        {
            activeTarget.Add(block);
            _activeBlocks.Add(block);
        }
        TrackTable(activeSource);
        _activePlainRun = activePlainRun;
        _activePlainText = activePlainText;

        CommitSourceState(activeSource, displayedRawText, stableSource.Length);
        return true;
    }

    // Only reuse rows in a single top-level pipe table. A blank line or a changed
    // snapshot goes through the ordinary full parse, including the final correction.
    private void TrackTable(string source)
    {
        _tableHeaderEnd = _tableRowEnd = 0;
        if (_activeBlocks is not [BlockUIContainer { Child: MarkdownTableView view }] ||
            !source.StartsWith('|') || source.Contains("[^", StringComparison.Ordinal))
            return;
        int first = source.IndexOf('\n');
        int second = first < 0 ? -1 : source.IndexOf('\n', first + 1);
        if (second < 0 || source[first + 1] != '|' ||
            view.Table.RowGroups[0].Rows.Count != 1 + RowCount(source.AsSpan(second + 1)))
            return;
        _tableHeaderEnd = second + 1;
        _tableRowEnd = source.LastIndexOf('\n') + 1;
    }

    private static int RowCount(ReadOnlySpan<char> text) =>
        text.Count('\n') + (text.IsEmpty || text[^1] == '\n' ? 0 : 1);

    private bool TryAppendTable(string source)
    {
        if (_tableRowEnd == 0 || _activeBlocks is not [BlockUIContainer { Child: MarkdownTableView view }] ||
            source.Contains("[^", StringComparison.Ordinal))
            return false;
        var tail = source.AsSpan(_tableRowEnd);
        if (tail.IsEmpty || tail[0] != '|')
            return false;

        var fragment = string.Concat(source.AsSpan(0, _tableHeaderEnd), tail);
        ParsedCharacterCount += fragment.Length;
        int keep = view.Table.RowGroups[0].Rows.Count - (_displayedRawText.EndsWith('\n') ? 0 : 1);
        if (!MarkdownRenderer.TryUpdateTable(view, fragment, keep, RowCount(tail), _fontSize))
            return false;
        _tableRowEnd = source.LastIndexOf('\n') + 1;
        return true;
    }

    private void CommitSourceState(
        string activeSource,
        string displayedRawText,
        int stableCharacterCount)
    {
        CommittedCharacterCount += stableCharacterCount;
        _pendingSource.Clear();
        _pendingSource.Append(activeSource);
        _displayedRawText = displayedRawText;
    }

    internal static bool IsSimplePlainTextTail(string source)
    {
        if (source.Length == 0)
            return false;
        if (source.StartsWith("- ", StringComparison.Ordinal) ||
            source.StartsWith("+ ", StringComparison.Ordinal) ||
            source.StartsWith("---", StringComparison.Ordinal) ||
            source.Contains("://", StringComparison.Ordinal) ||
            source.Contains('@') ||
            source.Contains("++", StringComparison.Ordinal) ||
            source.Contains("==", StringComparison.Ordinal) ||
            source.Contains('^') ||
            source.Contains('$') ||
            StartsWithOrderedListMarker(source))
        {
            return false;
        }

        foreach (var character in source)
        {
            if (character is '\r' or '\n' or '`' or '*' or '_' or '[' or ']' or '#' or '>' or '|' or '~' or '<' or '\\' or '&')
                return false;
        }

        return true;
    }

    private static bool StartsWithOrderedListMarker(string source)
    {
        var index = 0;
        while (index < source.Length && char.IsDigit(source[index]))
            index++;
        return index > 0 &&
            index + 1 < source.Length &&
            source[index] is '.' or ')' &&
            source[index + 1] == ' ';
    }

    private string GetDisplayedRawText(string rawText)
    {
        IsCollapsed = rawText.Length > _maxDisplayCharacters;
        if (!IsCollapsed)
            return rawText;

        var length = _maxDisplayCharacters;
        if (length > 0 && length < rawText.Length &&
            char.IsHighSurrogate(rawText[length - 1]) && char.IsLowSurrogate(rawText[length]))
        {
            length--;
        }

        return rawText[..length];
    }

    private bool TryRenderFragment(string source, bool isFinal, out IReadOnlyList<Block> blocks)
    {
        if (source.Length == 0)
        {
            blocks = Array.Empty<Block>();
            return true;
        }

        ParsedCharacterCount += source.Length;
        return MarkdownRenderer.TryRenderBlocks(source, _fontSize, isFinal, out blocks);
    }

    private void Reset()
    {
        _rawText = string.Empty;
        ResetDocumentState();
        ResetFootnoteLine();
    }

    private void ResetFootnoteLine()
    {
        _footnoteLine = FootnoteLineState.LineStart;
        _footnoteIndent = 0;
    }

    // Equivalent to scanning lines for an optional <=3-space indent, "[^" and a "]:" pair,
    // kept incremental because "[^label]" and ":" may arrive in different chunks. A false
    // positive (e.g. "[^x]" followed by another "]:") only costs one extra rebuild.
    private bool CompletesFootnoteDefinition(string appended)
    {
        var completed = false;
        foreach (var character in appended)
        {
            if (character == '\n')
            {
                ResetFootnoteLine();
                continue;
            }

            switch (_footnoteLine)
            {
                case FootnoteLineState.LineStart:
                    if (character == '[')
                        _footnoteLine = FootnoteLineState.AfterBracket;
                    else if (character == ' ')
                    {
                        _footnoteIndent = 1;
                        _footnoteLine = FootnoteLineState.LeadingSpace;
                    }
                    else
                        _footnoteLine = FootnoteLineState.Other;
                    break;
                case FootnoteLineState.LeadingSpace:
                    if (character == '[')
                        _footnoteLine = FootnoteLineState.AfterBracket;
                    else if (character == ' ' && _footnoteIndent < 3)
                        _footnoteIndent++;
                    else
                        _footnoteLine = FootnoteLineState.Other;
                    break;
                case FootnoteLineState.AfterBracket:
                    _footnoteLine = character == '^'
                        ? FootnoteLineState.InDefinition : FootnoteLineState.Other;
                    break;
                case FootnoteLineState.InDefinition:
                    if (character == ']')
                        _footnoteLine = FootnoteLineState.AfterCloseBracket;
                    break;
                case FootnoteLineState.AfterCloseBracket:
                    if (character == ':')
                    {
                        completed = true;
                        _footnoteLine = FootnoteLineState.Other;
                    }
                    else if (character != ']')
                        _footnoteLine = FootnoteLineState.InDefinition;
                    break;
                case FootnoteLineState.Other:
                    break;
            }
        }
        return completed;
    }

    private void ResetDocumentState()
    {
        Document.Blocks.Clear();
        _activeDocument?.Blocks.Clear();
        _activeBlocks.Clear();
        _tableHeaderEnd = _tableRowEnd = 0;
        _pendingSource.Clear();
        _displayedRawText = string.Empty;
        _activePlainRun = null;
        _activePlainText = null;
        CommittedCharacterCount = 0;
        ParsedCharacterCount = 0;
        _renderFrameCount = 0;
        _totalRenderDurationMs = 0;
        _maxRenderDurationMs = 0;
        _allocatedBytes = 0;
    }

    private void RemoveActiveBlocks()
    {
        var activeTarget = _activeDocument?.Blocks ?? Document.Blocks;
        foreach (var block in _activeBlocks)
            activeTarget.Remove(block);
        _activeBlocks.Clear();
        _tableHeaderEnd = _tableRowEnd = 0;
        _activePlainRun = null;
        _activePlainText = null;
    }

    internal static int FindStablePrefixLength(string source)
    {
        var stableEnd = 0;
        var inFence = false;
        string? mathCloser = null;
        var fenceCharacter = '\0';
        var fenceLength = 0;
        var lineStart = 0;

        while (lineStart < source.Length)
        {
            var lineFeed = source.IndexOf('\n', lineStart);
            if (lineFeed < 0)
                break;

            var lineLength = lineFeed - lineStart;
            if (lineLength > 0 && source[lineFeed - 1] == '\r')
                lineLength--;
            var line = source.AsSpan(lineStart, lineLength);

            if (mathCloser is not null)
            {
                if (line.Contains(mathCloser, StringComparison.Ordinal))
                    mathCloser = null;
            }
            else if (!inFence && MathMarkdown.DisplayCloser(line.TrimStart()) is { } closer)
            {
                if (!line.TrimStart()[2..].Contains(closer, StringComparison.Ordinal))
                    mathCloser = closer;
            }
            else if (TryReadFence(line, out var marker, out var markerLength))
            {
                if (!inFence)
                {
                    inFence = true;
                    fenceCharacter = marker;
                    fenceLength = markerLength;
                }
                else if (marker == fenceCharacter && markerLength >= fenceLength && IsClosingFence(line, markerLength))
                {
                    inFence = false;
                }
            }
            else if (!inFence && line.Trim().IsEmpty)
            {
                stableEnd = lineFeed + 1;
            }

            lineStart = lineFeed + 1;
        }

        return stableEnd;
    }

    private static bool TryReadFence(ReadOnlySpan<char> line, out char marker, out int markerLength)
    {
        marker = '\0';
        markerLength = 0;
        var offset = 0;
        while (offset < line.Length && offset < 3 && line[offset] == ' ')
            offset++;
        if (offset >= line.Length || line[offset] is not ('`' or '~'))
            return false;

        marker = line[offset];
        while (offset + markerLength < line.Length && line[offset + markerLength] == marker)
            markerLength++;
        return markerLength >= 3;
    }

    private static bool IsClosingFence(ReadOnlySpan<char> line, int markerLength)
    {
        var offset = 0;
        while (offset < line.Length && offset < 3 && line[offset] == ' ')
            offset++;
        return line[(offset + markerLength)..].Trim().IsEmpty;
    }
}
