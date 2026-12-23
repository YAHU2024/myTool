using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace QuickTranslate.Helpers;

internal sealed class MathFormulaView : Decorator
{
    private readonly string _tex;
    private readonly bool _display;
    private MathFormulaRenderer? _waitingFor;
    internal string Source { get; }

    private MathFormulaView(string source, string tex, bool display)
    {
        Source = source;
        _tex = tex;
        _display = display;
        Child = new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap };
        Cursor = Cursors.Arrow;
        AutomationProperties.SetName(this, source);
        var copy = new MenuItem { Header = "复制 LaTeX" };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(Source); }
            catch (System.Runtime.InteropServices.COMException) { /* Clipboard is busy. */ }
        };
        ContextMenu = new ContextMenu { Items = { copy } };
        Loaded += (_, _) => Render();
        Unloaded += (_, _) => StopWaiting();
    }

    internal static Inline CreateInline(string source, string? tex, bool display) =>
        string.IsNullOrWhiteSpace(tex) || tex.Length > 8192
            ? new Run(source)
            : new InlineUIContainer(new MathFormulaView(source, tex, display))
            {
                BaselineAlignment = BaselineAlignment.Baseline
            };

    internal static Block CreateBlock(string source, string? tex) =>
        string.IsNullOrWhiteSpace(tex) || tex.Length > 8192
            ? new Paragraph(new Run(source))
            : new BlockUIContainer(new MathFormulaView(source, tex, true))
            {
                Margin = new Thickness(0, 6, 0, 10)
            };

    private void StopWaiting()
    {
        _waitingFor?.StopWaiting(Render);
        _waitingFor = null;
    }

    private async void Render()
    {
        StopWaiting();
        if (!IsLoaded || Child is not TextBlock)
            return;
        var renderer = MathFormulaRenderer.Current;
        var result = await renderer.RenderAsync(_tex, _display);
        if (!IsLoaded || Child is not TextBlock)
            return;
        if (result is null)
        {
            if (_waitingFor is null && renderer.WaitForHost(Render))
                _waitingFor = renderer;
            return;
        }

        var scale = TextElement.GetFontSize(this) / 48;
        var image = new Image
        {
            Source = result.Bitmap,
            Width = result.Bitmap.PixelWidth * scale,
            Height = result.Bitmap.PixelHeight * scale,
            Stretch = Stretch.Fill,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        TextBlock.SetBaselineOffset(this, result.Baseline * scale);
        if (!_display && image.Width <= 300)
        {
            Child = image;
            return;
        }
        var viewer = new FormulaScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Focusable = false,
            Content = image
        };
        viewer.SetResourceReference(StyleProperty, "FormulaScrollViewer");
        Child = viewer;
    }

    private sealed class FormulaScrollViewer : ScrollViewer
    {
        private ScrollBarHint? _hint;

        public FormulaScrollViewer()
        {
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
}
