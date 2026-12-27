using System.Windows.Interop;
using System.Drawing;

namespace Lens.Desktop.Browser;

/// One nonactivating render target. Never displayed, not a child of the manager or a widget.
internal sealed class RenderSurface : IDisposable
{
    readonly HwndSource source = new(new HwndSourceParameters("Lens.Offscreen")
    {
        WindowStyle = unchecked((int)0x80000000),
        ExtendedWindowStyle = 0x08000080,
        Width = 1200,
        Height = 800
    });
    CoreWebView2Controller? controller;
    public CoreWebView2 Page => controller!.CoreWebView2;
    public async Task Start(CoreWebView2Environment environment)
    {
        controller = await environment.CreateCoreWebView2ControllerAsync(source.Handle)
            .WaitAsync(TimeSpan.FromSeconds(20));
        controller.Bounds = new Rectangle(0, 0, 1200, 800);
        controller.IsVisible = true;
        PageTools.Configure(Page, false);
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
    public async Task Navigate(string url, int width, int height)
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
        await Page.CallDevToolsProtocolMethodAsync("Emulation.setDeviceMetricsOverride", window).WaitAsync(TimeSpan.FromSeconds(4));
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Complete(object? s, CoreWebView2NavigationCompletedEventArgs e) =>
            loaded.TrySetResult(e.IsSuccess && e.HttpStatusCode < 400);
        void CheckOrigin(object? s, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!Wire.SameSite(url, e.Uri))
            {
                e.Cancel = true;
                loaded.TrySetException(new LensException("사이트 주소가 바뀌었습니다. 원본에서 로그인을 확인하세요."));
            }
        }
        Page.NavigationCompleted += Complete;
        Page.NavigationStarting += CheckOrigin;
        try
        {
            Page.Navigate(url);
            if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(25)))
                throw new LensException("페이지를 열지 못했습니다. 네트워크와 로그인을 확인하세요.");
        }
        finally
        {
            Page.NavigationCompleted -= Complete;
            Page.NavigationStarting -= CheckOrigin;
        }
    }

    public Task<byte[]> Capture(Clip area) => PageTools.Capture(Page, area);
    public void Dispose()
    {
        controller?.Close();
        source.Dispose();
    }
}
