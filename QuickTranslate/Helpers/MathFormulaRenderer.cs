using System.IO;
using System.Text.Json;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace QuickTranslate.Helpers;

internal sealed record FormulaImage(BitmapSource Bitmap, double Baseline);

// One invisible, local-only MathJax host per UI dispatcher. Never navigate to a provider
// URL or splice TeX into HTML/JavaScript. The WebView is not in the window's visual tree.
internal sealed class MathFormulaRenderer : IDisposable
{
    private const string Origin = "https://math.quicktranslate.invalid/";
    [ThreadStatic] private static MathFormulaRenderer? _current;
    internal static MathFormulaRenderer Current => _current ??= new MathFormulaRenderer();
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<(string Tex, bool Display), Task<FormulaImage?>> _pending = [];
    private readonly Dictionary<(string Tex, bool Display), FormulaImage?> _cache = [];
    private readonly Queue<(string Tex, bool Display)> _order = [];
    private readonly SemaphoreSlim _slots = new(4);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<int, TaskCompletionSource<string>> _responses = [];
    private Task<bool>? _startup;
    private long _retryAfter;
    private CoreWebView2Controller? _controller;
    private HwndSource? _parent;
    private int _sequence;
    private long _pixels;

    private MathFormulaRenderer() => _dispatcher.ShutdownStarted += OnShutdown;

    public Task<FormulaImage?> RenderAsync(string tex, bool display)
    {
        var key = (tex, display);
        if (_cache.TryGetValue(key, out var image))
            return Task.FromResult(image);
        if (_pending.TryGetValue(key, out var task))
            return task;
        if (_shutdown.IsCancellationRequested || _pending.Count >= 256 || tex.Length is 0 or > 8192)
            return Task.FromResult<FormulaImage?>(null);

        return _pending[key] = RenderCoreAsync(key);
    }

    private async Task<FormulaImage?> RenderCoreAsync((string Tex, bool Display) key)
    {
        await Dispatcher.Yield(DispatcherPriority.Background);
        int id = ++_sequence;
        var acquired = false;
        try
        {
            var token = _shutdown.Token;
            await _slots.WaitAsync(token);
            acquired = true;
            if (_startup is { IsCompletedSuccessfully: true, Result: false } && Environment.TickCount64 >= _retryAfter)
                _startup = null;
            _startup ??= TryStartAsync();
            if (!await _startup.WaitAsync(TimeSpan.FromSeconds(15), token))
                return null;
            var response = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _responses.Add(id, response);
            _controller!.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new { id, tex = key.Tex, display = key.Display }));
            var json = await response.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            using var doc = JsonDocument.Parse(json);
            FormulaImage? result = null;
            if (doc.RootElement.TryGetProperty("png", out var png))
            {
                var bytes = png.GetBytesFromBase64();
                using var input = new MemoryStream(bytes);
                var bitmap = BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                bitmap.Freeze();
                result = new FormulaImage(bitmap, doc.RootElement.GetProperty("baseline").GetDouble());
            }
            _cache.Add(key, result);
            _order.Enqueue(key);
            _pixels += PixelCount(result);
            while (_order.Count > 128 || _pixels > 6_000_000)
            {
                _cache.Remove(_order.Dequeue(), out var old);
                _pixels -= PixelCount(old);
            }
            return result;
        }
        catch (Exception)
        {
            // Missing runtime, shutdown or failed rasterization: the view retains its exact source.
            return null;
        }
        finally
        {
            _responses.Remove(id);
            _pending.Remove(key);
            if (acquired)
                _slots.Release();
        }
    }

    private static long PixelCount(FormulaImage? image) =>
        image is null ? 0 : (long)image.Bitmap.PixelWidth * image.Bitmap.PixelHeight;

    private async Task<bool> TryStartAsync()
    {
        try
        {
            await StartAsync();
            return !_shutdown.IsCancellationRequested;
        }
        catch (Exception)
        {
            // Observe late initialization errors even if callers have already timed out.
            // Avoid repeatedly starting a missing runtime on every streaming frame.
            _retryAfter = Environment.TickCount64 + 30_000;
            CloseHost();
            return false;
        }
    }

    private async Task StartAsync()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuickTranslate", "MathWebView2");
        var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: folder);
        _shutdown.Token.ThrowIfCancellationRequested();
        _parent = new HwndSource(new HwndSourceParameters("QuickTranslate.Math") { WindowStyle = 0, Width = 1, Height = 1 });
        var controller = await environment.CreateCoreWebView2ControllerAsync(_parent.Handle);
        if (_shutdown.IsCancellationRequested)
        {
            controller.Close();
            return;
        }
        _controller = controller;
        controller.IsVisible = false;
        var web = controller.CoreWebView2;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.AreDevToolsEnabled = false;
        web.Settings.AreDefaultScriptDialogsEnabled = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.NavigationStarting += (_, e) => e.Cancel = e.Uri != Origin;
        web.NewWindowRequested += (_, e) => e.Handled = true;
        web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        web.WebResourceRequested += (_, e) =>
        {
            var file = e.Request.Uri switch
            {
                Origin => "render.html",
                Origin + "tex-svg.js" => "tex-svg.js",
                _ => null
            };
            var stream = file is null ? null : typeof(MathFormulaRenderer).Assembly
                .GetManifestResourceStream("QuickTranslate.Assets.MathJax." + file);
            e.Response = stream is null
                ? environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : environment.CreateWebResourceResponse(stream, 200, "OK",
                    "Cache-Control: no-store\r\nContent-Type: " + (file == "render.html" ? "text/html" : "application/javascript"));
        };
        web.WebMessageReceived += (_, e) =>
        {
            if (e.Source != Origin)
                return;
            var json = e.WebMessageAsJson;
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
                ready.TrySetResult();
            else if (_responses.TryGetValue(doc.RootElement.GetProperty("id").GetInt32(), out var response))
                response.TrySetResult(json);
        };
        web.Navigate(Origin);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), _shutdown.Token);
    }

    private void OnShutdown(object? sender, EventArgs e) => Dispose();

    private void CloseHost()
    {
        try { _controller?.Close(); }
        catch (System.Runtime.InteropServices.COMException) { /* The browser process has already exited. */ }
        _controller = null;
        _parent?.Dispose();
        _parent = null;
    }

    public void Dispose()
    {
        if (_shutdown.IsCancellationRequested)
            return;
        _dispatcher.ShutdownStarted -= OnShutdown;
        _shutdown.Cancel();
        CloseHost();
        _cache.Clear();
        _order.Clear();
        _current = null;
    }
}
