using System.IO;
using System.Windows;
using System.Windows.Controls;
using QuickTranslate.Helpers;
using QuickTranslate.UI;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        if (args is ["logs"])
        {
            return app.Run(Samples.LogPreview());
        }

        var verify = args is ["--verify"];
        var selected = verify ? "math" : args.FirstOrDefault() ?? "math";
        var scene = Samples.Scenes.FirstOrDefault(s => s.Id == selected);
        if (scene is null || args.Length > 1)
            return 2;
        using var renderer = MathFormulaRenderer.Initialize(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuickTranslate", verify ? "MathWebView2-DesktopCheck" : "MathWebView2-Demo"));
        var window = new FloatingWindow
        {
            Title = "QuickTranslate Markdown 演示",
            ShowActivated = true,
            ShowInTaskbar = true,
            Topmost = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            MaxHeight = Math.Min(800, SystemParameters.WorkArea.Height)
        };
        // Keep a short initial scene from centering too low for later, taller scenes.
        var area = SystemParameters.WorkArea;
        window.Top = area.Top + (area.Height - window.MaxHeight) / 2;
        window.SuspendAutoHide();
        var toolbar = new DemoToolbar(window, scene);
        window.Left = area.Left + (area.Width - window.Width) / 2;
        // Keep the production body, scroll and selection hosts intact.
        var parent = (Grid)window.TitleBar.Parent;
        parent.Children.Remove(window.TitleBar);
        var header = new StackPanel();
        header.Children.Add(window.TitleBar);
        header.Children.Add(toolbar);
        parent.Children.Add(header);
        // BeginReplacement hides the window until the presenter finishes layout.
        window.Opacity = 1;
        window.IsHitTestVisible = true;
        window.HideRequested += () => window.Dispatcher.InvokeAsync(window.Close);
        window.ContentRendered += (_, _) => window.Activate();
        if (verify)
        {
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.ContentRendered += Verify;
            async void Verify(object? sender, EventArgs e)
            {
                window.ContentRendered -= Verify;
                app.Shutdown(await DesktopCheck.RunAsync(window, toolbar));
            }
        }
        return app.Run(window);
    }
}
