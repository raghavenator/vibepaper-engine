using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveWallpaper.App.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveWallpaper.App.Wallpapers;

/// <summary>Shows a local web page, using the engine of Microsoft Edge (WebView2).</summary>
internal sealed class WebRenderer : IWallpaperRenderer
{
    // All pages share one environment: one browser process and one user data folder.
    private static readonly Lazy<Task<CoreWebView2Environment>> SharedEnvironment = new(() =>
        CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: Path.Combine(AppPaths.LocalData, "WebView2"),
            options: new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required")));

    private readonly string _folder;
    private readonly string _page;
    private readonly string _host;
    private readonly bool _acceptsProperties;
    private int _viewWidth;
    private JsonObject? _properties, _unsentProperties;
    private string _outlines = ""; // svg, see ShowOutlines

    private readonly Grid _view = new() { Background = Brushes.Black };
    private readonly Image _still = new() { Stretch = Stretch.Fill }; // shown instead of the page while paused
    private readonly WebView2 _web = new() { DefaultBackgroundColor = System.Drawing.Color.Black };

    private bool _ready, _disposed;
    private bool _wantPaused, _isPaused, _changingPause;

    private const int MaxCrashesPerMinute = 5;
    private readonly Queue<DateTime> _graphicsCrashes = new();
    private bool _graphicsLost;

    private readonly TaskCompletionSource _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public FrameworkElement View => _view;

    /// <summary>Completes when the page has loaded, or has failed to.</summary>
    public Task Loaded => _loaded.Task;
    public event Action<string>? Failed;

    /// <param name="htmlFile">Full path of the page. It can load anything in its own folder and below.</param>
    /// <param name="acceptsProperties">For wallpapers being designed: lets <see cref="SendProperties"/> reach the page.</param>
    /// <param name="viewWidth">For the small preview: the width the page should pretend to have, see vibepaper.js.</param>
    public WebRenderer(string htmlFile, bool acceptsProperties = false, int viewWidth = 0)
    {
        _acceptsProperties = acceptsProperties;
        _viewWidth = viewWidth;
        _folder = Path.GetDirectoryName(htmlFile)!;
        _page = Path.GetFileName(htmlFile);

        // The folder is served to the page as if it were a website. Compared to a file:// address this lets
        // scripts load images and data next to them, without giving the page access to the rest of the disk.
        // A name per folder keeps the saved data of different wallpapers apart.
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_folder.ToLowerInvariant())))[..16];
        _host = $"w{id.ToLowerInvariant()}.example";

        _view.Children.Add(_still);
        _view.Children.Add(_web);
    }

    public async void Start()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(await SharedEnvironment.Value);
            if (_disposed)
                return;
            Configure(_web.CoreWebView2);
            OpenPage();
            _ready = true;
            await UpdatePauseAsync();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            Failed?.Invoke("Web wallpapers need the Microsoft Edge WebView2 Runtime, which isn't installed.");
        }
        catch (Exception ex)
        {
            if (_disposed)
                return; // removed while still starting
            Log.Write($"Web page failed to start: {ex}");
            Failed?.Invoke("The web page could not be started.");
        }
    }

    private void OpenPage()
    {
        var query = _viewWidth > 0 ? $"?viewWidth={_viewWidth}" : "";
        _web.CoreWebView2.Navigate($"https://{_host}/{Uri.EscapeDataString(_page)}{query}");
    }

    private void Configure(CoreWebView2 core)
    {
        core.SetVirtualHostNameToFolderMapping(_host, _folder, CoreWebView2HostResourceAccessKind.DenyCors);
        core.IsMuted = true;

        // A wallpaper is a picture, not a browser: no menus, dialogs, shortcuts, popups, downloads or prompts.
        // Pages may be made by strangers, so the app never listens to messages from them. It only sends some,
        // to wallpapers that are being designed.
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreHostObjectsAllowed = false;
        settings.IsWebMessageEnabled = _acceptsProperties;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.AreDevToolsEnabled = false;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var target) && target.Host == _host)
                return;
            e.Cancel = true; // don't let a wallpaper turn into some other website
            Log.Write("Blocked a web wallpaper from leaving its own page.");
        };

        core.NavigationCompleted += (_, e) =>
        {
            _loaded.TrySetResult();
            _unsentProperties = _properties; // a page that was loaded again has forgotten them
            SendUnsentProperties();
            if (_outlines.Length > 0)
                _ = SetOutlinesAsync(_outlines);
            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                Failed?.Invoke($"The page could not be loaded ({e.WebErrorStatus}).");
        };
        core.ProcessFailed += (_, e) =>
        {
            Log.Write($"Web process problem: {e.ProcessFailedKind}, {e.Reason}");
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.GpuProcessExited)
                OnGraphicsCrashed();
            // Helper processes (graphics, network) are restarted by WebView2 itself. These two are not.
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessExited)
                Failed?.Invoke("The web page crashed.");
        };
    }

    /// <summary>
    /// WebView2 restarts its graphics process, but everything the page had drawn and kept is gone, which leaves
    /// most wallpapers black. Loading the page again works for any of them.
    /// </summary>
    private async void OnGraphicsCrashed()
    {
        var now = DateTime.UtcNow;
        _graphicsCrashes.Enqueue(now);
        while (now - _graphicsCrashes.Peek() > TimeSpan.FromMinutes(1))
            _graphicsCrashes.Dequeue();
        if (_graphicsCrashes.Count > MaxCrashesPerMinute)
        {
            Failed?.Invoke("The graphics keep crashing."); // maybe because of this page, so don't go on forever
            return;
        }

        _graphicsLost = true;
        await Task.Delay(1000); // the new process needs a moment
        ReopenIfGraphicsLost();
    }

    /// <summary>A paused page can't load, so it waits for the pause to end.</summary>
    private void ReopenIfGraphicsLost()
    {
        if (!_graphicsLost || _disposed || !_ready || _changingPause || _isPaused)
            return;
        _graphicsLost = false;
        Log.Write("Loading the web page again, because its graphics were lost.");
        try
        {
            OpenPage();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"Loading it again failed: {ex.Message}"); // the whole browser is gone, which is reported separately
        }
    }

    /// <summary>Changes the settings of a generated wallpaper while it runs.</summary>
    public void SendProperties(JsonObject properties)
    {
        _properties = _unsentProperties = (JsonObject)properties.DeepClone();
        SendUnsentProperties();
    }

    /// <summary>Waits with sending while the page is loading or paused. Only the latest values matter.</summary>
    private void SendUnsentProperties()
    {
        if (_unsentProperties is null || !_loaded.Task.IsCompleted || _changingPause || _isPaused || _disposed)
            return;
        _web.CoreWebView2.PostWebMessageAsJson(new JsonObject { ["properties"] = _unsentProperties.DeepClone() }.ToJsonString());
        _unsentProperties = null;
    }

    public void SendViewWidth(int viewWidth)
    {
        if (viewWidth == _viewWidth)
            return;
        _viewWidth = viewWidth;
        if (_ready && !_disposed)
            _web.CoreWebView2.PostWebMessageAsJson(new JsonObject { ["viewWidth"] = viewWidth }.ToJsonString());
    }

    /// <summary>
    /// Draws the outlines of these monitors over a wallpaper being designed, and dims what lies outside them. Done
    /// in the page, because WPF can't draw on top of a web view. An empty list removes them.
    /// </summary>
    public void ShowOutlines(IReadOnlyList<Rect> screens, int width, int height)
    {
        var boxes = string.Concat(screens.Select(r => $"M{(int)r.X} {(int)r.Y}h{(int)r.Width}v{(int)r.Height}h{-(int)r.Width}z"));
        _outlines = screens.Count == 0 ? "" :
            $"<svg viewBox='0 0 {width} {height}' preserveAspectRatio='none' style='width:100%;height:100%;display:block'>" +
            $"<path d='M0 0h{width}v{height}h{-width}z{boxes}' fill='#000' fill-opacity='.6' fill-rule='evenodd'/>" +
            $"<path d='{boxes}' fill='none' stroke='#fff' stroke-opacity='.8' stroke-width='3' vector-effect='non-scaling-stroke'/></svg>";
        _ = SetOutlinesAsync(_outlines);
    }

    private async Task SetOutlinesAsync(string svg)
    {
        if (!_acceptsProperties || !_loaded.Task.IsCompleted || _disposed)
            return;
        try
        {
            await _web.CoreWebView2.ExecuteScriptAsync($$"""
                (() => {
                  let box = document.getElementById("vibepaper-outlines");
                  if (!box) {
                    box = document.createElement("div");
                    box.id = "vibepaper-outlines";
                    box.style.cssText = "position:fixed;inset:0;z-index:2147483647;pointer-events:none";
                    document.documentElement.append(box);
                  }
                  box.innerHTML = {{JsonSerializer.Serialize(svg)}};
                })()
                """);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Log.Write($"The monitor outlines could not be shown: {ex.Message}"); // closed in the meantime, most likely
        }
    }

    public void Pause() => RequestPause(true);
    public void Resume() => RequestPause(false);

    private async void RequestPause(bool paused)
    {
        _wantPaused = paused;
        try
        {
            await UpdatePauseAsync();
        }
        catch (Exception ex) when (_disposed || ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!_disposed)
                Log.Write($"Pausing the web page failed: {ex.Message}");
        }
    }

    /// <summary>Brings the page to the last requested state. Requests made while this is busy are picked up too.</summary>
    private async Task UpdatePauseAsync()
    {
        if (!_ready || _changingPause)
            return;
        _changingPause = true;
        try
        {
            while (_isPaused != _wantPaused && !_disposed)
            {
                bool pause = _wantPaused;
                if (pause)
                    await FreezeAsync();
                else
                    Thaw();
                _isPaused = pause;
            }
        }
        finally
        {
            _changingPause = false;
            ReopenIfGraphicsLost();
            SendUnsentProperties();
        }
    }

    private async Task FreezeAsync()
    {
        // Only a hidden page can be suspended, and hiding it would leave a black desktop. So leave a picture of
        // the last moment in its place. Best effort: a page that is fully covered may never deliver one.
        if (await CaptureAsync() is { } picture)
            _still.Source = picture;
        if (_disposed)
            return;

        _web.Visibility = Visibility.Hidden; // the page sees "document.hidden" and stops animating
        await _web.CoreWebView2.TrySuspendAsync(); // and this stops its scripts and timers altogether
    }

    /// <summary>A picture of the page as it looks now, or null if it doesn't deliver one.</summary>
    public async Task<BitmapSource?> CaptureAsync()
    {
        var png = new MemoryStream();
        if (_outlines.Length > 0)
            await SetOutlinesAsync(""); // they are only for the designer
        var capture = _web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
        bool captured = await Task.WhenAny(capture, Task.Delay(2000)) == capture && capture.IsCompletedSuccessfully;
        if (_outlines.Length > 0)
            await SetOutlinesAsync(_outlines);
        if (!captured)
            return null;
        png.Position = 0;
        return BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }

    private void Thaw()
    {
        _web.CoreWebView2.Resume();
        _web.Visibility = Visibility.Visible;
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        _web.Dispose();
        _still.Source = null;
        Log.Write("Web page closed.");
        return ValueTask.CompletedTask;
    }
}
