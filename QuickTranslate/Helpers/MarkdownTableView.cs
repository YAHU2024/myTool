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
    private readonly double[] _widths;
    private readonly double[] _minimums;

    internal MarkdownTableView(Table table, double[] widths, double[] minimums, double fontSize)
    {
        Table = table;
        _widths = widths;
        _minimums = minimums;
        var document = MarkdownRenderer.CreateDocument(fontSize);
        document.Blocks.Add(table);
        Host = new RichTextBox { Document = document };
        MarkdownInteraction.ConfigureSelectableHost(Host, "表格");
        Content = Host;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        // WPF reserves a small inset on both sides of a RichTextBox.
        var natural = _widths.Sum() + 12;
        var minimum = _minimums.Sum() + 12;
        var width = double.IsFinite(constraint.Width) ? Math.Max(minimum, constraint.Width) : natural;
        if (Host.Width != width)
        {
            Host.Width = width;
            var extra = Math.Max(0, width - natural) / _widths.Length;
            var fraction = natural <= width ? 1 : (width - minimum) / (natural - minimum);
            for (int i = 0; i < _widths.Length; i++)
                Table.Columns[i].Width = new GridLength(_minimums[i] + (_widths[i] - _minimums[i]) * fraction + extra);
        }
        return base.MeasureOverride(constraint);
    }
}
