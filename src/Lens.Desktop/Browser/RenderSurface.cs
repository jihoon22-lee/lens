using System.Windows.Interop;
using System.Text;
using System.Drawing;
namespace Lens.Desktop.Browser;

/// One nonactivating render target. Never displayed, not a child of the manager or a widget.
internal sealed class RenderSurface : IDisposable
{
    readonly HwndSource source = new(new HwndSourceParameters("Lens.Offscreen")
    {
        WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080,
        Width = 1200, Height = 800
    });
    CoreWebView2Controller? controller;
    public CoreWebView2 Page => controller!.CoreWebView2;
    public async Task Start(CoreWebView2Environment environment)
    {
        controller = await environment.CreateCoreWebView2ControllerAsync(source.Handle);
        controller.Bounds = new Rectangle(0, 0, 1200, 800);
        controller.IsVisible = true;
        Page.IsMuted = true;
        Page.Settings.AreHostObjectsAllowed = false;
        Page.Settings.IsWebMessageEnabled = false;
        Page.Settings.AreDefaultScriptDialogsEnabled = false;
        Page.ScriptDialogOpening += (_, _) => { };
        Page.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        Page.NewWindowRequested += (_, e) => e.Handled = true;
        Page.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
    }

    public async Task<byte[]> Capture(Clip area)
    {
        var request = JsonSerializer.Serialize(new
        {
            format = "png", fromSurface = true, captureBeyondViewport = true,
            clip = new { x = area.X, y = area.Y, width = area.Width, height = area.Height, scale = 1 }
        });
        var result = await Page.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", request)
            .WaitAsync(TimeSpan.FromSeconds(8));
        using var data = JsonDocument.Parse(result);
        return data.RootElement.GetProperty("data").GetBytesFromBase64();
    }

    public void Dispose()
    {
        controller?.Close();
        source.Dispose();
    }
}
