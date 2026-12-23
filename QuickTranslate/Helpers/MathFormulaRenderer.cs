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
    internal static MathFormulaRenderer Current => _current ??= new MathFormulaRenderer(DefaultFolder());
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Dictionary<(string Tex, bool Display), Task<FormulaImage?>> _pending = [];
    private readonly Dictionary<(string Tex, bool Display), FormulaImage?> _cache = [];
    private readonly Queue<(string Tex, bool Display)> _order = [];
    private readonly SemaphoreSlim _slots = new(4);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<int, TaskCompletionSource<string>> _responses = [];
    private Task<bool>? _startup;
    private long _retryAfter;
    private readonly string _folder;
    private readonly Func<string, Task<CoreWebView2Environment>> _createEnvironment;
    private readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(30) };
    private string _stage = "environment";
    private bool _retryScheduled;
    private event Action? Ready;
    private CoreWebView2Controller? _controller;
    private HwndSource? _parent;
    private int _sequence;
    private long _pixels;

    private static string DefaultFolder()
    {
        // Test hosts and standalone previews must never borrow the installed application's profile.
        if (System.Reflection.Assembly.GetEntryAssembly() != typeof(MathFormulaRenderer).Assembly)
            return Path.Combine(AppContext.BaseDirectory, "MathWebView2");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuickTranslate", "MathWebView2");
    }

    private MathFormulaRenderer(string folder, Func<string, Task<CoreWebView2Environment>>? createEnvironment = null)
    {
        _folder = folder;
        _createEnvironment = createEnvironment ?? (path => CoreWebView2Environment.CreateAsync(userDataFolder: path));
        _dispatcher.ShutdownStarted += OnShutdown;
        _retry.Tick += RetryStartup;
    }

    internal static MathFormulaRenderer Initialize(string folder,
        Func<string, Task<CoreWebView2Environment>>? createEnvironment = null, TimeSpan? retryInterval = null)
    {
        if (_current is not null)
            throw new InvalidOperationException("Formula renderer already initialized.");
        _current = new MathFormulaRenderer(Path.TrimEndingDirectorySeparator(folder), createEnvironment);
        if (retryInterval is { } interval)
            _current._retry.Interval = interval;
        return _current;
    }

    internal bool WaitForHost(Action retry)
    {
        if (_shutdown.IsCancellationRequested || _startup is null || _startup is { IsCompletedSuccessfully: true, Result: true })
            return false;
        Ready += retry;
        if (_startup.IsCompleted && _retryScheduled)
            _retry.Start();
        return true;
    }

    internal void StopWaiting(Action retry)
    {
        Ready -= retry;
        if (Ready is null)
            _retry.Stop();
    }

    private void RetryStartup(object? sender, EventArgs e)
    {
        _retry.Stop();
        if (Ready is not null && _retryScheduled)
            _startup = TryStartAsync(automatic: true);
    }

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
            _startup ??= TryStartAsync(automatic: false);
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
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error)
        {
            Logger.Debug(nameof(MathFormulaRenderer), "math.render.fallback",
                FailureContext(error, _responses.ContainsKey(id) ? "render" : "startup", false));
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

    internal static object FailureContext(Exception error, string stage, bool alternate) =>
        new { stage, alternate, error_type = error.GetType().Name, hresult = $"0x{error.HResult:X8}" };

    private async Task<bool> TryStartAsync(bool automatic)
    {
        _retry.Stop();
        _retryScheduled = false;
        var recovering = _retryAfter != 0;
        Logger.Info(nameof(MathFormulaRenderer), "math.host.starting", new { automatic });
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var alternate = attempt == 1;
            _stage = "environment";
            try
            {
                await StartAsync(alternate ? _folder + "-fallback" : _folder);
                _shutdown.Token.ThrowIfCancellationRequested();
            }
            catch (Exception error)
            {
                CloseHost();
                if (_shutdown.IsCancellationRequested)
                    return false;
                var conflict = !alternate && error.HResult == unchecked((int)0x8007139F)
                    && _stage is "environment" or "controller";
                Logger.Warn(nameof(MathFormulaRenderer), conflict ? "math.host.profile_conflict" : "math.host.failed",
                    FailureContext(error, _stage, alternate));
                if (conflict)
                    continue;

                _retryAfter = Environment.TickCount64 + (long)_retry.Interval.TotalMilliseconds;
                _retryScheduled = !automatic && error is not WebView2RuntimeNotFoundException;
                if (Ready is not null && _retryScheduled)
                    _retry.Start();
                return false;
            }

            _retryAfter = 0;
            Logger.Info(nameof(MathFormulaRenderer), recovering || alternate ? "math.host.recovered" : "math.host.ready",
                new { alternate, automatic });
            // RenderCoreAsync yields before joining the shared startup task.
            Ready?.Invoke();
            return true;
        }
        return false;
    }

    private async Task StartAsync(string folder)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var environment = await _createEnvironment(folder);
        _shutdown.Token.ThrowIfCancellationRequested();
        _stage = "controller";
        _parent = new HwndSource(new HwndSourceParameters("QuickTranslate.Math") { WindowStyle = 0, Width = 1, Height = 1 });
        var controller = await environment.CreateCoreWebView2ControllerAsync(_parent.Handle);
        if (_shutdown.IsCancellationRequested)
        {
            controller.Close();
            return;
        }
        _controller = controller;
        _stage = "navigation";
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
        _retry.Stop();
        _retry.Tick -= RetryStartup;
        Ready = null;
        _shutdown.Cancel();
        CloseHost();
        _cache.Clear();
        _order.Clear();
        if (ReferenceEquals(_current, this))
            _current = null;
    }
}
