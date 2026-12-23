using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Navigation;
using QuickTranslate.Helpers;

namespace QuickTranslate.UI;

/// <summary>
/// Shared actions for every selectable Markdown host. Selection lifecycle remains
/// owned by the containing view because streaming updates have different scopes.
/// </summary>
internal static class MarkdownInteraction
{
    /// <param name="scrollable">
    /// When true the host keeps an auto vertical scrollbar (e.g. a full changelog
    /// document); when false the host disables its own scrollbar because the
    /// parent view manages scrolling (streaming conversation).
    /// </param>
    public static void ConfigureSelectableHost(
        RichTextBox markdown,
        string automationName,
        bool scrollable = false)
    {
        markdown.IsReadOnly = true;
        markdown.IsUndoEnabled = false;
        markdown.IsReadOnlyCaretVisible = false;
        markdown.IsDocumentEnabled = true;
        markdown.Focusable = true;
        markdown.IsTabStop = false;
        markdown.BorderThickness = new Thickness(0);
        markdown.Background = System.Windows.Media.Brushes.Transparent;
        markdown.Padding = new Thickness(0);
        markdown.VerticalScrollBarVisibility = scrollable
            ? ScrollBarVisibility.Auto
            : ScrollBarVisibility.Disabled;
        markdown.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        markdown.SelectionBrush = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(0x4D, 0xB6, 0xAC));
        markdown.SelectionOpacity = 0.45;
        AutomationProperties.SetName(markdown, automationName);
        AttachActions(markdown);
    }

    public static void AttachActions(RichTextBox markdown, Action<Uri>? openLink = null)
    {
        // TextBoxBase enables logical scrolling on PART_ContentHost when it applies
        // the template. FlowDocumentView then relays embedded/link MakeVisible
        // rectangles at (0,0). Use visual coordinates in parent-scrolled documents
        // so visible clicks stay put and offscreen keyboard targets still scroll.
        MarkdownSelection.Attach(markdown);
        markdown.Loaded += UseVisualScrollCoordinates;
        // Replacing RichTextBox.Document reattaches its render scope and resets
        // the viewer without raising Loaded again.
        markdown.TextChanged += UseVisualScrollCoordinates;
        System.Windows.Input.CommandManager.AddPreviewExecutedHandler(markdown, CopySelection);
        markdown.AddHandler(Button.ClickEvent, new RoutedEventHandler(CodeCopyButton_Click));
        markdown.AddHandler(
            Hyperlink.RequestNavigateEvent,
            new RequestNavigateEventHandler((_, e) => Navigate(e, openLink ?? OpenLink)));
    }

    private static void UseVisualScrollCoordinates(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, e.OriginalSource) &&
            sender is RichTextBox { VerticalScrollBarVisibility: ScrollBarVisibility.Disabled } host &&
            host.Template?.FindName("PART_ContentHost", host) is ScrollViewer { CanContentScroll: true } viewer)
            viewer.CanContentScroll = false;
    }

    private static void CopySelection(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
    {
        if (e.Command != System.Windows.Input.ApplicationCommands.Copy ||
            sender is not RichTextBox host || !ReferenceEquals(e.OriginalSource, host) ||
            SelectionWithFormulas(host.Selection) is not { } text)
            return;
        e.Handled = true;
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.COMException) { /* Clipboard is busy. */ }
    }

    internal static string? SelectionWithFormulas(TextRange selection)
    {
        // Each table owns its document. WPF normalizes ranges spanning cells to
        // rectangles, so never split such a range at an inline formula.
        if (selection.Start.DocumentStart.GetAdjacentElement(LogicalDirection.Forward) is Table table)
            return TableText(table, selection);

        // Preserve normal WPF copy formats for text-only selections.
        System.Text.StringBuilder? result = null;
        var start = selection.Start;
        for (var cursor = start; cursor is not null && cursor.CompareTo(selection.End) < 0;
            cursor = cursor.GetNextContextPosition(LogicalDirection.Forward))
        {
            var content = cursor.GetAdjacentElement(LogicalDirection.Forward) switch
            {
                MathFormulaView view => view.Source,
                Border { Tag: MarkdownCodeBlock code } => code.Code,
                MarkdownTableView grid => TableText(grid.Table, null),
                _ => null
            };
            if (content is null)
                continue;
            result ??= new();
            result.Append(new TextRange(start, cursor).Text);
            result.Append(content);
            start = cursor.GetNextContextPosition(LogicalDirection.Forward)!;
        }
        return result?.Append(new TextRange(start, selection.End).Text).ToString();
    }

    private static string TableText(Table table, TextRange? selection)
    {
        var lines = new List<string>();
        foreach (var row in table.RowGroups[0].Rows)
        {
            var fields = new List<string>();
            foreach (var cell in row.Cells)
            {
                var start = cell.ContentStart;
                var end = cell.ContentEnd;
                if (selection is not null)
                {
                    if (selection.Start.CompareTo(start) >= 0 && selection.End.CompareTo(end) <= 0)
                        return CellText(selection.Start, selection.End);
                    // Contains includes the next cell's insertion point at the right edge.
                    if (!selection.Contains(start.GetInsertionPosition(LogicalDirection.Forward)) ||
                        !selection.Contains(end.GetInsertionPosition(LogicalDirection.Backward)))
                        continue;
                }
                fields.Add(CellText(start, end));
            }
            if (fields.Count > 0)
                lines.Add(string.Join('\t', fields));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string CellText(TextPointer start, TextPointer end)
    {
        var result = new System.Text.StringBuilder();
        for (var pos = start; pos.CompareTo(end) < 0; pos = pos.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (pos.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.Text)
            {
                var run = pos.GetTextInRun(LogicalDirection.Forward);
                result.Append(run, 0, Math.Min(run.Length, pos.GetOffsetToPosition(end)));
            }
            else if (pos.GetAdjacentElement(LogicalDirection.Forward) is MathFormulaView formula)
                result.Append(formula.Source);
            else if (pos.GetAdjacentElement(LogicalDirection.Forward) is LineBreak &&
                     pos.GetPointerContext(LogicalDirection.Forward) == TextPointerContext.ElementStart)
                result.AppendLine();
        }
        return result.ToString();
    }

    private static void CodeCopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button { Tag: MarkdownCodeBlock metadata } button)
            return;

        try
        {
            Clipboard.SetText(metadata.Code);
            TransientButtonFeedback.ShowCopySuccess(button, "\u29C9");
            e.Handled = true;
        }
        catch
        {
            // Clipboard access can be temporarily unavailable.
        }
    }

    private static void Navigate(RequestNavigateEventArgs e, Action<Uri> openLink)
    {
        // A table has its own host inside the answer. Consume the request once.
        e.Handled = true;
        if (e.Uri is { IsAbsoluteUri: true } target &&
            MarkdownRenderer.IsSafeLink(target.AbsoluteUri, out var uri) && uri is not null)
            openLink(uri);
    }

    private static void OpenLink(Uri uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            Logger.Warn("MarkdownInteraction", $"Could not open a Markdown link: {exception.GetType().Name}");
        }
    }
}
