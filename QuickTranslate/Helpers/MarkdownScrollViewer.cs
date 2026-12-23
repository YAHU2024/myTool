using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickTranslate.Helpers;

internal class MarkdownScrollViewer : ScrollViewer
{
    private ScrollBarHint? _hint;

    public MarkdownScrollViewer()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;
        SetResourceReference(StyleProperty, "FormulaScrollViewer");
        PreviewMouseMove += (_, _) => RevealIfScrollable();
        LostMouseCapture += (_, _) => RevealIfScrollable();
        ScrollChanged += (_, e) =>
        {
            if (e.HorizontalChange != 0 || e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0)
                RevealIfScrollable();
        };
    }

    private void RevealIfScrollable()
    {
        if (ScrollableWidth > 0)
            (_hint ??= new ScrollBarHint(this)).Reveal();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // ScrollViewer consumes the wheel even with vertical scrolling disabled.
        // Leave it unhandled so the enclosing Markdown viewport scrolls normally.
    }
}
