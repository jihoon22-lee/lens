using System.Windows.Interop;
using System.Drawing;

namespace Lens.Desktop.Browser;

internal sealed class NetworkFailure(string message) : Exception(message);

internal sealed class AuthRequiredException(string message) : Exception(message);

/// One nonactivating render target. Never displayed, not a child of the manager or a widget.
internal sealed class RenderSurface : IDisposable
{
    static readonly string[] AuthPathTokens =
        ["/login", "/signin", "/sign-in", "/log-in", "/auth", "/oauth", "/sso", "/session/new", "/account/login"];
    static readonly string[] AuthHostTokens =
        ["login.", "signin.", "auth.", "sso.", "oauth.", "accounts.", "nid."];

    internal static bool LooksLikeAuthUrl(string originalUrl, string currentUrl)
    {
        if (!Wire.IsWeb(currentUrl))
            return false;
        var current = new Uri(currentUrl);
        var path = current.AbsolutePath.ToLowerInvariant();
        if (AuthPathTokens.Any(token => path.Contains(token, StringComparison.Ordinal)))
            return true;
        if (!Wire.SameSite(originalUrl, currentUrl))
        {
            var host = current.Host.ToLowerInvariant();
            if (AuthHostTokens.Any(token => host.StartsWith(token, StringComparison.Ordinal) || host.Contains("." + token, StringComparison.Ordinal)))
                return true;
        }
        return false;
    }
    readonly HwndSource source = new(new HwndSourceParameters("Lens.Offscreen")
    {
        WindowStyle = unchecked((int)0x80000000),
        ExtendedWindowStyle = 0x08000080,
        Width = 1200,
        Height = 800
    });
    CoreWebView2Controller? controller;
    public bool Failed { get; private set; }
    public bool ScriptPreloaded { get; private set; }
    public event Action? ProcessLost;
    public CoreWebView2 Page => controller!.CoreWebView2;
    public bool Ready => controller != null && !Failed;
    public void DisablePreload() => ScriptPreloaded = false;
    public async Task Start(CoreWebView2Environment environment)
    {
        controller = await environment.CreateCoreWebView2ControllerAsync(source.Handle)
            .WaitAsync(TimeSpan.FromSeconds(20));
        controller.Bounds = new Rectangle(0, 0, 1200, 800);
        controller.IsVisible = true;
        PageTools.Configure(Page, false);
        ScriptPreloaded = await PageTools.Preload(Page);
        Page.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                Failed = true;
                ProcessLost?.Invoke();
            }
        };
        // These filters belong to the background document only. Interactive login
        // and forms in the user's browser use a different WebView2 controller.
        Page.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.Document);
        Page.WebResourceRequested += (_, e) =>
        {
            if (e.Request.Method is "GET" or "HEAD" or "OPTIONS")
                return;
            e.Response = environment.CreateWebResourceResponse(null, 405, "Method Not Allowed", "Allow: GET, HEAD, OPTIONS");
        };
    }
    public async Task Navigate(string url, int width, int height, CancellationToken cancellation = default)
    {
        if (!Wire.IsWeb(url))
            throw new LensException("웹 주소를 확인하세요.");
        var window = JsonSerializer.Serialize(new
        {
            width = Math.Clamp(width, 300, 4096),
            height = Math.Clamp(height, 240, 4096),
            deviceScaleFactor = 1,
            mobile = false
        });
        await Page.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", window).WaitAsync(TimeSpan.FromSeconds(4), cancellation);
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Complete(object? s, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.HttpStatusCode is 401 or 403)
                loaded.TrySetException(new AuthRequiredException("로그인 또는 접근 권한을 확인하세요."));
            else if (!e.IsSuccess || e.HttpStatusCode is 408 or 429 or >= 500)
                loaded.TrySetException(new NetworkFailure("사이트에 연결하지 못했습니다. 잠시 후 다시 시도합니다."));
            else
                loaded.TrySetResult(e.HttpStatusCode < 400);
        }
        void CheckOrigin(object? s, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!Wire.SameSite(url, e.Uri))
            {
                e.Cancel = true;
                loaded.TrySetException(LooksLikeAuthUrl(url, e.Uri)
                    ? new AuthRequiredException("로그인이 필요합니다. 원본에서 로그인한 뒤 다시 확인하세요.")
                    : new LensException("사이트 주소가 바뀌었습니다. 원본에서 로그인을 확인하세요."));
            }
        }
        void Interrupted() => loaded.TrySetException(new LensException("브라우저가 중단됐습니다. 다시 갱신하세요."));
        ProcessLost += Interrupted;
        Page.NavigationCompleted += Complete;
        Page.NavigationStarting += CheckOrigin;
        try
        {
            Page.Navigate(url);
            if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(25), cancellation))
                throw new LensException("페이지를 열지 못했습니다. 네트워크와 로그인을 확인하세요.");
        }
        finally
        {
            ProcessLost -= Interrupted;
            if (!Failed)
            {
                Page.NavigationCompleted -= Complete;
                Page.NavigationStarting -= CheckOrigin;
            }
        }
    }

    public async Task ResetAsync()
    {
        if (Failed || controller == null)
            return;
        try
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Completed(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult();
            void Interrupted() => done.TrySetResult();
            ProcessLost += Interrupted;
            Page.NavigationCompleted += Completed;
            try
            {
                Page.Navigate("about:blank");
                await done.Task.WaitAsync(TimeSpan.FromSeconds(3));
            }
            finally
            {
                ProcessLost -= Interrupted;
                if (!Failed)
                    Page.NavigationCompleted -= Completed;
            }
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Failed = true;
        }
    }

    public Task<byte[]> Capture(Clip area) => PageTools.Capture(Page, area);
    public void Dispose()
    {
        try
        { controller?.Close(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        finally { source.Dispose(); }
    }
}
