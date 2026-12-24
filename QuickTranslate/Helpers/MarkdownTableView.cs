using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using QuickTranslate.UI;

namespace QuickTranslate.Helpers;

// A separate read-only document preserves WPF cell selection while only the table pans.
internal sealed class MarkdownTableView : MarkdownScrollViewer
{
    internal Table Table { get; }
    internal RichTextBox Host { get; }
    private double[] Widths { get; }
    private double[] Minimums { get; }
    private bool _dirty;

    internal MarkdownTableView(Table table, double[] widths, double[] minimums, double fontSize)
    {
        Table = table;
        Widths = widths;
        Minimums = minimums;
        var document = MarkdownRenderer.CreateDocument(fontSize);
        document.Blocks.Add(table);
        Host = new RichTextBox { Document = document };
        MarkdownInteraction.ConfigureSelectableHost(Host, "表格");
        Content = Host;
    }

    internal void IncludeWidth(int index, double width, bool canWrap)
    {
        var preferred = Math.Clamp(Math.Ceiling(width), 54, 330);
        var minimum = canWrap ? Math.Min(preferred, 164) : preferred;
        if (preferred <= Widths[index] && minimum <= Minimums[index])
            return;
        Widths[index] = Math.Max(Widths[index], preferred);
        Minimums[index] = Math.Max(Minimums[index], minimum);
        InvalidateColumns();
    }

    internal void InvalidateColumns()
    {
        _dirty = true;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size constraint)
    {
        // WPF reserves a small inset on both sides of a RichTextBox.
        var natural = Widths.Sum() + 12;
        var minimum = Minimums.Sum() + 12;
        var width = double.IsFinite(constraint.Width) ? Math.Max(minimum, constraint.Width) : natural;
        if (_dirty || Host.Width != width)
        {
            _dirty = false;
            Host.Width = width;
            var extra = Math.Max(0, width - natural) / Widths.Length;
            var fraction = natural <= width ? 1 : (width - minimum) / (natural - minimum);
            for (int i = 0; i < Widths.Length; i++)
                Table.Columns[i].Width = new GridLength(Minimums[i] + (Widths[i] - Minimums[i]) * fraction + extra);
        }
        return base.MeasureOverride(constraint);
    }
}
