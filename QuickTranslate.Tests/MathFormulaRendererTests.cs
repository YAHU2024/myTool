using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using QuickTranslate.Core;
using QuickTranslate.Helpers;
using QuickTranslate.Models;
using QuickTranslate.UI;
using Xunit;

namespace QuickTranslate.Tests;

public sealed class MathFormulaRendererTests
{
    private const int InvalidState = unchecked((int)0x8007139F);

    [Theory]
    [InlineData(InvalidState, 2)]
    [InlineData(unchecked((int)0x80070005), 1)]
    public Task Startup_OnlyRetriesProfileConflictOnceAndSharesFailure(int errorCode, int attempts) =>
        RunAsync(async () =>
        {
            var paths = new List<string>();
            using var renderer = MathFormulaRenderer.Initialize("test-profile", path =>
            {
                paths.Add(path);
                throw new COMException("synthetic failure", errorCode);
            });
            var results = await Task.WhenAll(renderer.RenderAsync("x", true), renderer.RenderAsync("y", false));
            Assert.All(results, Assert.Null);
            Assert.Null(await renderer.RenderAsync("z", true));
            Assert.Equal(attempts, paths.Count);
            Assert.Equal(attempts, paths.Distinct().Count());
            Assert.Equal("test-profile", paths[0]);
        });

    [Fact]
    public void HostFailureDiagnostic_ExcludesExceptionMessageAndProfilePath()
    {
        var error = new COMException(@"C:\secret-profile\private \frac{secret}{value}", InvalidState);
        var json = JsonSerializer.Serialize(MathFormulaRenderer.FailureContext(error, "controller", false));
        Assert.Contains("0x8007139F", json);
        Assert.Contains("controller", json);
        Assert.Contains("COMException", json);
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("private", json);
    }

    [SkippableFact]
    public Task ProfileConflict_RealAlternateHostRendersAllFourFollowUpFormulas()
    {
        Skip.If(Environment.GetEnvironmentVariable("QUICKTRANSLATE_TEST_MATH") != "1",
            "Set QUICKTRANSLATE_TEST_MATH=1 on a Windows desktop with WebView2.");
        return RunAsync(async () =>
        {
            var primary = Path.Combine(AppContext.BaseDirectory, "MathWebView2");
            var paths = new List<string>();
            using var renderer = MathFormulaRenderer.Initialize(primary, path =>
            {
                paths.Add(path);
                // A controller cannot join a browser process with a different DPI awareness.
                if (path == primary)
                    throw new COMException("incompatible profile", InvalidState);
                return CoreWebView2Environment.CreateAsync(userDataFolder: path);
            });
            string[] formulas = [
                @"\frac{d^2y}{dx^2} + 3\frac{dy}{dx} + 2y = \sin(x)",
                @"\int_{0}^{1}\int_{0}^{1}\int_{0}^{1} e^{-(x^2+y^2+z^2)}\,dx\,dy\,dz",
                @"L(x,y,\lambda) = f(x,y) - \lambda (g(x,y) - c)",
                @"\mathcal{F}\{f(x)\} = \int_{-\infty}^{\infty} f(x)e^{-2\pi i x \xi}\,dx"
            ];
            var images = await Task.WhenAll(formulas.Select(tex => renderer.RenderAsync(tex, true)));
            Assert.All(images, Assert.NotNull);
            Assert.Equal(2, paths.Count);
            Assert.NotEqual(primary, paths[1]);
            Assert.NotNull(await renderer.RenderAsync("x", false));
            Assert.Equal(2, paths.Count);
        });
    }

    [SkippableFact]
    public Task HostRecovery_ReplacesVisibleSourceWithoutReloadAndSkipsUnloadedFormula()
    {
        Skip.If(Environment.GetEnvironmentVariable("QUICKTRANSLATE_TEST_MATH") != "1",
            "Set QUICKTRANSLATE_TEST_MATH=1 on a Windows desktop with WebView2.");
        return RunAsync(async () =>
        {
            var retryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = 0;
            using var renderer = MathFormulaRenderer.Initialize(Path.Combine(AppContext.BaseDirectory, "MathWebView2"),
                async path =>
                {
                    if (++calls == 1)
                        throw new TimeoutException();
                    retryStarted.TrySetResult();
                    await resume.Task;
                    return await CoreWebView2Environment.CreateAsync(userDataFolder: path);
                }, TimeSpan.FromMilliseconds(50));
            var panel = new StackPanel();
            var window = new Window { Content = panel, Opacity = 0, ShowActivated = false, ShowInTaskbar = false };
            var keep = CreateFormula("x");
            var remove = CreateFormula("y");
            panel.Children.Add(keep);
            panel.Children.Add(remove);
            try
            {
                window.Show();
                await retryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal("$$x$$", Assert.IsType<TextBlock>(keep.Child).Text);
                panel.Children.Remove(remove);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(remove.IsLoaded);
                var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                keep.LayoutUpdated += (_, _) =>
                {
                    if (keep.Child is ScrollViewer { Content: Image })
                        rendered.TrySetResult();
                };
                resume.TrySetResult();
                await rendered.Task.WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Equal("$$y$$", Assert.IsType<TextBlock>(remove.Child).Text);
                Assert.Equal(2, calls);
            }
            finally
            {
                resume.TrySetResult();
                window.Close();
            }
        });

        static MathFormulaView CreateFormula(string tex)
        {
            var block = (BlockUIContainer)MathFormulaView.CreateBlock("$$" + tex + "$$", tex);
            var view = (MathFormulaView)block.Child;
            block.Child = null;
            return view;
        }
    }

    [Theory]
    [InlineData("能量$E=mc^2$与质量")]
    [InlineData("价格$5，代入$\\frac{a}{b}$得到结果。")]
    [InlineData("如果 $ x^2 $ 成立。")]
    [InlineData("A $x$ 和 $y$。")]
    [InlineData(@"A \(\frac{a}{b}\) B")]
    [InlineData(@"A $\sqrt{x}$ B")]
    [InlineData(@"A \[x_1^2\] B")]
    [InlineData("$$x^2$$")]
    [InlineData("$$\n\\frac{1}{2}\n$$")]
    [InlineData("\\[\n\\begin{aligned}x&=1\\\\y&=2\\end{aligned}\n\\]")]
    [InlineData("前文\n$$\nx^2\n$$\n后文")]
    public Task Formulas_PreserveSourceAcrossWpfSelection(string source) => OnSta(() =>
    {
        var result = MarkdownRenderer.RenderDetailed(source, isFinal: true);
        Assert.Empty(result.CodeBlocks);
        Assert.Equal(source, result.RawText);
        var selection = Range(result.Document);
        var copied = MarkdownInteraction.SelectionWithFormulas(selection);
        Assert.Equal(source, copied?.ReplaceLineEndings("\n").TrimEnd());
    });

    [Theory]
    [InlineData(@"A \(\frac{a}{b}")]
    [InlineData(@"A $\frac{a}{b}")]
    [InlineData("$$\n\\frac{a}{b}")]
    [InlineData("\\[\n\\sqrt{x}")]
    [InlineData("cost $5 and $10")]
    [InlineData("$env:PATH and $HOME")]
    public Task UnfinishedFormulasAndCurrency_RemainText(string source) => OnSta(() =>
    {
        var selection = Range(MarkdownRenderer.RenderDetailed(source, isFinal: true).Document);
        Assert.Null(MarkdownInteraction.SelectionWithFormulas(selection));
        Assert.Equal(source, selection.Text.ReplaceLineEndings("\n").TrimEnd());
    });

    [Fact]
    public Task MathSyntax_LeavesCodeAndEscapedDollarsAlone() => OnSta(() =>
    {
        var result = MarkdownRenderer.RenderDetailed("\\$5 and `$x$`\n\n```tex\n\\[x\\]\n```");
        Assert.Equal(@"\[x\]", Assert.Single(result.CodeBlocks).Code);
        var selection = Range(result.Document);
        Assert.Null(MarkdownInteraction.SelectionWithFormulas(selection));
        Assert.Contains("$5 and $x$", selection.Text);
    });

    [Fact]
    public Task Folding_PreservesClosingDelimiter() => OnSta(() =>
    {
        const string formula = "$$\nx_1 + x_2\n$$";
        var result = MarkdownRenderer.RenderDetailed(formula + "\n\nfollowing paragraph", formula.Length);
        Assert.True(result.IsCollapsed);
        Assert.Equal(formula, result.DisplayedRawText);
        Assert.IsType<BlockUIContainer>(Assert.Single(result.Document.Blocks));
    });

    [Fact]
    public Task DisplayMath_TrailingPunctuationDoesNotSwallowNextParagraph() => OnSta(() =>
    {
        var doc = MarkdownRenderer.RenderDetailed("\\[\n\\sqrt{x}\n\\]。\n\n**下一段**").Document;
        Assert.IsType<BlockUIContainer>(doc.Blocks.FirstBlock);
        Assert.Contains("。", Range(doc).Text);
        Assert.Contains("下一段", Range(doc).Text);
        Assert.DoesNotContain("**", Range(doc).Text);
    });

    [Theory]
    [InlineData("$$", "$$")]
    [InlineData("\\[", "\\]")]
    public Task Streaming_WaitsForCloseAcrossBlankLines(string open, string close) => OnSta(() =>
    {
        var renderer = new StreamingMarkdownRenderer(16, 20_000, separateActiveDocument: true);
        const string prefix = "intro\n\n";
        var incomplete = open + "\n\\frac{a}{b}\n\n";
        Assert.True(renderer.Update(prefix + incomplete));
        Assert.Equal(prefix.Length, renderer.CommittedCharacterCount);
        Assert.Contains(@"\frac{a}{b}", Range(renderer.ActiveDocument!).Text);
        Assert.True(renderer.Update(prefix + incomplete + close + "\n\nnext"));
        var block = Assert.IsType<BlockUIContainer>(renderer.Document.Blocks.LastBlock);
        Assert.Equal(incomplete + close, Assert.IsType<MathFormulaView>(block.Child).Source);
        Assert.Equal("next", renderer.ActivePlainText);
    });

    [Fact]
    public Task Streaming_InlineFormulaSurvivesPlainTailAndCommit() => OnSta(() =>
    {
        var renderer = new StreamingMarkdownRenderer(16, int.MaxValue, separateActiveDocument: true);
        Assert.True(renderer.Update("A "));
        Assert.True(renderer.Update("A $x"));
        Assert.Contains("$x", Range(renderer.ActiveDocument!).Text);
        Assert.True(renderer.Update("A $x$ B"));
        var active = Assert.IsType<Paragraph>(renderer.ActiveDocument!.Blocks.FirstBlock);
        Assert.Single(active.Inlines.OfType<InlineUIContainer>());
        Assert.True(renderer.Update("A $x$ B\n\nnext"));
        var committed = Assert.IsType<Paragraph>(renderer.Document.Blocks.FirstBlock);
        var inline = Assert.Single(committed.Inlines.OfType<InlineUIContainer>());
        Assert.Equal("$x$", Assert.IsType<MathFormulaView>(inline.Child).Source);
    });

    [SkippableFact]
    public Task LocalMathJax_RendersAmsAndChineseAndIsolatesBadCommands()
    {
        Skip.If(Environment.GetEnvironmentVariable("QUICKTRANSLATE_TEST_MATH") != "1",
            "Set QUICKTRANSLATE_TEST_MATH=1 on a Windows desktop with WebView2.");
        return RunAsync(async () =>
        {
            using var renderer = MathFormulaRenderer.Current;
            var formulas = new[] { @"\frac{a}{b}", @"\begin{aligned}a&=b\\c&=d\end{aligned}",
                @"\begin{cases}x&x>0\\-x&x<0\end{cases}", @"\text{速度}=\frac{s}{t}", @"\sqrt{x^2+1}" };
            var bad = renderer.RenderAsync(@"\badcommand{x}", true);
            var images = await Task.WhenAll(formulas.Select(tex => renderer.RenderAsync(tex, true)));
            Assert.Null(await bad);
            Assert.All(images, image =>
            {
                Assert.NotNull(image);
                Assert.True(image.Bitmap.PixelWidth > 6 && image.Bitmap.PixelHeight > 6);
            });
            Assert.Same(images[0], await renderer.RenderAsync(formulas[0], true));
        });
    }

    [SkippableFact]
    public Task FloatingWindow_WheelOverRenderedMathScrollsMarkdownAndPreservesHorizontalOffset()
    {
        Skip.If(Environment.GetEnvironmentVariable("QUICKTRANSLATE_TEST_MATH") != "1",
            "Set QUICKTRANSLATE_TEST_MATH=1 on a Windows desktop with WebView2.");
        return RunAsync(async () =>
        {
            using var renderer = MathFormulaRenderer.Current;
            var wide = string.Join("+", Enumerable.Repeat("x_1", 20));
            Assert.NotNull(await renderer.RenderAsync(wide, true));
            Assert.NotNull(await renderer.RenderAsync("x", true));
            Assert.NotNull(await renderer.RenderAsync("x", false));
            var window = new FloatingWindow { Opacity = 0, ShowActivated = false, Topmost = false };
            try
            {
                window.SuspendAutoHide();
                window.BeginReplacement();
                var padding = string.Concat(Enumerable.Repeat("paragraph\n\n", 20));
                var text = padding + "inline $x$\n\n$$x$$\n\n$$" + wide + "$$\n\n" + padding;
                window.SetSessionView(Guid.NewGuid(), ContentType.Translation,
                    new ModeResultState(ModeResultStatus.Completed, text, null, 1, 0, false));
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var page = window.TranslationScroller;
                page.ScrollToVerticalOffset(page.ScrollableHeight / 2);
                var blocks = window.MarkdownDocumentHost.Document.Blocks;
                var formulas = blocks.OfType<BlockUIContainer>().Select(block => (MathFormulaView)block.Child).ToArray();
                var inline = blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<InlineUIContainer>()).Single();
                var wideViewer = Assert.IsAssignableFrom<ScrollViewer>(formulas[1].Child);
                wideViewer.ScrollToRightEnd();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var horizontalOffset = wideViewer.HorizontalOffset;
                Assert.True(horizontalOffset > 0);
                var bar = Assert.IsType<ScrollBar>(wideViewer.Template.FindName("PART_HorizontalScrollBar", wideViewer));
                var track = Assert.IsType<Track>(bar.Template.FindName("PART_Track", bar));
                Assert.Equal(Orientation.Horizontal, track.Orientation);
                Assert.False(track.IsDirectionReversed);
                var thumb = track.Thumb;
                Assert.Equal(4, thumb.ActualHeight - thumb.Padding.Top - thumb.Padding.Bottom);
                Assert.Same(window.FindResource("Win11Thumb"), track.Thumb.Style);
                AssertArrow(thumb);
                Assert.Equal(1, bar.Opacity);
                var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var opacity = DependencyPropertyDescriptor.FromProperty(UIElement.OpacityProperty, typeof(ScrollBar));
                void OnOpacityChanged(object? sender, EventArgs e)
                {
                    if (bar.Opacity == 0)
                        hidden.TrySetResult();
                }
                opacity.AddValueChanged(bar, OnOpacityChanged);
                try { await hidden.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
                finally { opacity.RemoveValueChanged(bar, OnOpacityChanged); }
                wideViewer.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                {
                    RoutedEvent = Mouse.PreviewMouseMoveEvent
                });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal(1, bar.Opacity);
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                thumb.RaiseEvent(new DragDeltaEventArgs(-24, 0) { RoutedEvent = Thumb.DragDeltaEvent });
                thumb.RaiseEvent(new DragCompletedEventArgs(-24, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(wideViewer.HorizontalOffset < horizontalOffset);
                horizontalOffset = wideViewer.HorizontalOffset;
                Assert.True(horizontalOffset > 0);

                foreach (var view in formulas.Append((MathFormulaView)inline.Child))
                {
                    var image = Assert.IsType<Image>(view.Child is ScrollViewer viewer ? viewer.Content : view.Child);
                    Assert.Null(view.ToolTip);
                    Assert.Equal(view.Source, AutomationProperties.GetName(view));
                    Assert.Equal("复制 LaTeX", Assert.IsType<MenuItem>(view.ContextMenu.Items[0]).Header);
                    AssertArrow(image);
                    var before = page.VerticalOffset;
                    RaiseWheel(image, -120);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    var after = page.VerticalOffset;
                    Assert.True(after > before, $"Wheel down: {before} -> {after}, formula {view.Source}");
                    RaiseWheel(image, 120);
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Assert.True(page.VerticalOffset < after);
                    Assert.Equal(horizontalOffset, wideViewer.HorizontalOffset);
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void AssertArrow(UIElement target)
    {
        var args = new QueryCursorEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        {
            RoutedEvent = Mouse.QueryCursorEvent,
            Cursor = Cursors.IBeam
        };
        target.RaiseEvent(args);
        Assert.Same(Cursors.Arrow, args.Cursor);
    }

    private static void RaiseWheel(UIElement target, int delta)
    {
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = Mouse.PreviewMouseWheelEvent
        };
        target.RaiseEvent(args);
        if (!args.Handled)
        {
            args.RoutedEvent = Mouse.MouseWheelEvent;
            target.RaiseEvent(args);
        }
    }

    private static TextRange Range(FlowDocument document) => new(document.ContentStart, document.ContentEnd);

    private static Task OnSta(Action test) => RunAsync(() =>
    {
        test();
        return Task.CompletedTask;
    });

    private static Task RunAsync(Func<Task> test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await test();
                    completion.TrySetResult();
                }
                catch (Exception ex)
                {
                    completion.TrySetException(ex);
                }
                finally
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                }
            });
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(35));
    }
}
