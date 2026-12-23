using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QuickTranslate.Helpers;
using QuickTranslate.UI;

// Runs only on explicit request, against the visible demo and its synthetic samples.
internal static class DesktopCheck
{
    public static async Task<int> RunAsync(FloatingWindow window, DemoToolbar toolbar)
    {
        var stage = "window";
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(window.IsVisible && window.IsHitTestVisible && window.Opacity == 1);
            stage = "foreground";
            if (!window.IsActive)
                window.Activate();
            await UntilAsync(() => window.IsActive &&
                Win32Api.GetForegroundWindow() == new WindowInteropHelper(window).Handle);
            stage = "math";
            var math = window.MarkdownDocumentHost.Document.Blocks.OfType<BlockUIContainer>()
                .Select(b => b.Child).OfType<MathFormulaView>().ToArray();
            Require(math.Length == 6);
            await UntilAsync(() => math.All(view => view.Child is ScrollViewer { Content: Image { Source: not null } }));
            await UntilAsync(() => math.Any(view => view.Child is ScrollViewer { ScrollableWidth: > 0 }));
            Save(window, "math");
            stage = "widths";
            foreach (var i in new[] { 2, 1, 0 })
            {
                toolbar.Widths.SelectedIndex = i;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Require(toolbar.Widths.TranslatePoint(new Point(toolbar.Widths.ActualWidth, 0), window).X <=
                    toolbar.Reload.TranslatePoint(new Point(), window).X);
                Require(toolbar.Logs.ActualWidth > 30);
                Require(toolbar.Logs.TranslatePoint(new Point(toolbar.Logs.ActualWidth, 0), window).X <= window.ActualWidth);
            }
            Require(math.Any(view => view.Child is ScrollViewer { ScrollableWidth: > 0 }));
            Save(window, "narrow");
            stage = "wheel";
            var wide = math.Select(view => (ScrollViewer)view.Child).First(v => v.ScrollableWidth > 0);
            window.MaxHeight = Math.Min(420, window.MaxHeight);
            wide.BringIntoView();
            wide.ScrollToRightEnd();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var page = window.TranslationScroller;
            var x = wide.HorizontalOffset;
            var y = page.VerticalOffset;
            Require(x > 0 && page.ScrollableHeight > 0);
            var up = y > 0;
            ((Image)wide.Content).RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice,
                Environment.TickCount, up ? 120 : -120)
            { RoutedEvent = Mouse.MouseWheelEvent });
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require((up ? page.VerticalOffset < y : page.VerticalOffset > y) && wide.HorizontalOffset == x);
            window.MaxHeight = Math.Min(800, SystemParameters.WorkArea.Height);
            toolbar.Speed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(Equals(toolbar.Speed.Content, "2×"));
            foreach (var scene in Samples.Scenes.Skip(1))
            {
                stage = scene.Id;
                toolbar.Scenes.SelectedItem = scene;
                if (scene.Id == "stream")
                {
                    await UntilAsync(() => window.CopyTextForTests.Length > 0 && window.StreamingMarkdownHost.IsVisible);
                    await UntilAsync(() => window.MarkdownDocumentHost.IsVisible);
                }
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Require(window.CopyTextForTests == scene.Text);
                Require((window.RootThoughtBlockForTests?.IsVisible == true) == (scene.Thought is not null));
                if (window.RootThoughtBlockForTests is { } thought)
                {
                    thought.ToggleButtonForTests.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Require(thought.IsExpandedForTests);
                    Require((thought.ScrollViewerForTests.ScrollableHeight > 0) == (scene.Id != "short"));
                    if (scene.Id == "thought")
                    {
                        var inner = thought.ScrollViewerForTests;
                        var innerBar = (FrameworkElement)inner.Template.FindName("PART_VerticalScrollBar", inner);
                        var pageBar = (FrameworkElement)page.Template.FindName("PART_VerticalScrollBar", page);
                        Require(innerBar.IsVisible && pageBar.IsVisible &&
                            innerBar.TranslatePoint(new Point(innerBar.ActualWidth, 0), window).X <
                            pageBar.TranslatePoint(new Point(), window).X);
                        page.ScrollToTop();
                        inner.ScrollToTop();
                        page.Tag = true;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        Save(window, "thought");
                    }
                }
                var host = window.MarkdownDocumentHost;
                var blocks = host.Document.Blocks.OfType<BlockUIContainer>().Select(b => b.Child);
                if (scene.Id is "integrity" or "selection" or "nested")
                {
                    var views = Formulas(host.Document).ToArray();
                    Require(views.Length == (scene.Id switch { "selection" => 4, "integrity" => 1, _ => 0 }));
                    await UntilAsync(() => views.All(view => view.Child is Image { Source: not null } or
                        ScrollViewer { Content: Image { Source: not null } }));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (scene.Id == "selection")
                        Require(blocks.OfType<MarkdownTableView>().All(grid => grid.ScrollableWidth == 0));
                    Save(window, scene.Id);
                    host.SelectAll();
                    Require(window.TryGetSecondarySelectionFromFocusedElement(host, out var text));
                    text = text.ReplaceLineEndings("\n");
                    if (scene.Id == "integrity")
                        Require(text.Contains("GET /api/{id}/users/{userId}") && text.Contains("a < b && c > d") &&
                            text.Contains("☑ 审核") && text.Contains("☐ 发布") && text.Contains("[3] 示例"));
                    else if (scene.Id == "selection")
                        Require(text.Contains("前文\n项\t值\nFOO\t$x$\nBAR\t2\nprint(123)\n后文") &&
                            text.Contains("甲\n乙") && text.Contains("$|x|$"));
                    else
                        Require(text.Contains("层级12 内容") && text.Contains("graph TD") &&
                            window.TranslationScroller.ScrollableWidth == 0);
                    host.Selection.Select(host.Document.ContentStart, host.Document.ContentStart);
                }
                if (scene.Id == "wide")
                {
                    var grid = blocks.OfType<MarkdownTableView>().Single();
                    foreach (int index in new[] { 0, 1, 2, 0 })
                    {
                        toolbar.Widths.SelectedIndex = index;
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        grid.ScrollToRightEnd();
                        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                        var last = grid.Table.RowGroups[0].Rows[1].Cells.Last().Blocks.Last();
                        var end = last.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
                        var start = last.ContentStart.GetCharacterRect(LogicalDirection.Forward);
                        Require(grid.HorizontalOffset > 0 && window.TranslationScroller.ScrollableWidth == 0 &&
                            Math.Abs(end.Y - start.Y) < 1 && end.X - grid.HorizontalOffset <= grid.ViewportWidth &&
                            start.X > grid.HorizontalOffset);
                        Save(window, $"wide-{index}");
                    }
                }
                if (scene.Id == "large")
                {
                    Require(window.ExpandMarkdownButton.IsVisible &&
                        blocks.OfType<MarkdownTableView>().Single().Table.RowGroups[0].Rows.Count == 41);
                    Save(window, "large");
                    window.ExpandMarkdownButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Require(!window.ExpandMarkdownButton.IsVisible && window.CopyTextForTests == scene.Text &&
                        host.Document.Blocks.OfType<BlockUIContainer>().Select(b => b.Child)
                            .OfType<MarkdownTableView>().Single().Table.RowGroups[0].Rows.Count == 256 &&
                        new TextRange(host.Document.ContentStart, host.Document.ContentEnd).Text.TrimEnd().EndsWith("结束"));
                }
                if (scene.Id == "code")
                {
                    var code = blocks.OfType<Border>().Last();
                    var scroll = ((DockPanel)code.Child).Children.OfType<MarkdownScrollViewer>().Single();
                    scroll.ScrollToRightEnd();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Require(scroll.HorizontalOffset > 0);
                    Save(window, "code-end");
                }
                if (scene.Id == "mixed")
                    Save(window, "mixed");
            }

            stage = "replace";
            toolbar.Stream.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await UntilAsync(() => window.CopyTextForTests.Length > 0);
            toolbar.Scenes.SelectedIndex = 1;
            toolbar.Reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(window.CopyTextForTests == Samples.Scenes[1].Text && !toolbar.IsStreaming);

            stage = "logs";
            toolbar.Logs.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var logs = window.OwnedWindows.OfType<LogViewerWindow>().Single();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Require(logs.IsVisible && logs.EntriesListView.Items.Count == 500);
            Save(logs, "logs");
            logs.SearchTextBox.Text = "event_002";
            Require(logs.EntriesListView.Items.Count == 1);
            logs.LogFileComboBox.SelectedIndex = 2;
            Require(logs.EntriesListView.Items.Count == 0);
            logs.Close();
            stage = "close";
            toolbar.Stream.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(toolbar.IsStreaming);
            window.Close();
            Require(!toolbar.IsStreaming);
            Console.WriteLine("Desktop checks passed. Snapshots: " + AppContext.BaseDirectory);
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Desktop check failed at {stage} ({error.GetType().Name}).");
            return 1;
        }
    }

    private static IEnumerable<MathFormulaView> Formulas(FlowDocument document)
    {
        for (var pos = document.ContentStart; pos is not null; pos = pos.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (pos.GetAdjacentElement(LogicalDirection.Forward) is MathFormulaView formula)
                yield return formula;
            else if (pos.GetAdjacentElement(LogicalDirection.Forward) is MarkdownTableView grid)
                foreach (var child in Formulas(grid.Host.Document))
                    yield return child;
        }
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException();
    }

    private static async Task UntilAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!ready())
            await Task.Delay(40, timeout.Token);
    }

    private static void Save(Window window, string name)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),
            (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(AppContext.BaseDirectory, $"preview-{name}.png"));
        encoder.Save(file);
    }
}
