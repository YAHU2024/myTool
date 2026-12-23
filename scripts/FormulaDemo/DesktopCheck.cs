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
