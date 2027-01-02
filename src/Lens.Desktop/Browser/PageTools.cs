using System.Reflection;
using System.Text;
using Microsoft.Web.WebView2.Core;

namespace Lens.Desktop.Browser;

internal sealed class LensException(string message) : Exception(message);

internal sealed record PickResult(Anchor? Anchor, Reading? Reading, string? Error)
{
    public bool Ready => Reading?.Valid() == true && Anchor?.Valid() == true && Reading.Kind == Anchor.Kind;
}

/// Keep scripts in an isolated JS realm. The page never receives a host object.
internal sealed class PageTools(CoreWebView2 browser)
{
    public const string WorldName = "lens.widgets.v1";
    private int world;
    private bool scriptLoaded;
    public int CdpCalls { get; private set; }
    public bool FallbackInjected { get; private set; }
    static readonly Lazy<string> code = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("lens-picker.js")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    });
    public static async Task<bool> Preload(CoreWebView2 page)
    {
        try
        {
            var args = JsonSerializer.Serialize(new { source = code.Value, worldName = WorldName });
            await page.CallDevToolsProtocolMethodAsync("Page.addScriptToEvaluateOnNewDocument", args)
                .WaitAsync(TimeSpan.FromSeconds(4));
            return true;
        }
        catch (Exception) { return false; }
    }
    public static void Configure(CoreWebView2 page, bool interactive)
    {
        page.Settings.AreHostObjectsAllowed = false;
        page.Settings.IsWebMessageEnabled = false;
        page.Settings.AreDevToolsEnabled = false;
        page.Settings.IsPasswordAutosaveEnabled = false;
        page.Settings.IsGeneralAutofillEnabled = false;
        page.Settings.AreDefaultScriptDialogsEnabled = interactive;
        page.IsMuted = true;
        page.SetVirtualHostNameToFolderMapping("demo.lens.test", Path.Combine(AppContext.BaseDirectory, "Example"),
            CoreWebView2HostResourceAccessKind.DenyCors);
        page.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        page.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (interactive && e.IsUserInitiated && Wire.IsWeb(e.Uri))
                page.Navigate(e.Uri);
        };
        page.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        page.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        page.NavigationStarting += (_, e) =>
        {
            if (!Wire.IsWeb(e.Uri) && e.Uri != "about:blank")
                e.Cancel = true;
        };
        if (!interactive)
        {
            page.ScriptDialogOpening += (_, _) => { };
            page.BasicAuthenticationRequested += (_, e) => e.Cancel = true;
        }
    }
    async Task<JsonElement> Call(string method, object args)
    {
        CdpCalls++;
        var text = await browser.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args))
            .WaitAsync(TimeSpan.FromSeconds(8));
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 128 });
        return doc.RootElement.Clone();
    }
    public async Task Attach(bool preloaded = false)
    {
        var tree = await Call("Page.getFrameTree", new
        {
        });
        var frameId = tree.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        var realm = await Call("Page.createIsolatedWorld", new
        {
            frameId,
            worldName = WorldName
        });
        world = realm.GetProperty("executionContextId").GetInt32();
        if (preloaded)
        {
            scriptLoaded = false;
            return;
        }
        await Eval(code.Value + "\n;true");
        scriptLoaded = true;
    }
    async Task<(bool Ok, JsonElement Value)> TryEval(string expression)
    {
        var root = await Call("Runtime.evaluate", new
        {
            expression,
            contextId = world,
            returnByValue = true,
            awaitPromise = true
        });
        if (root.TryGetProperty("exceptionDetails", out _) ||
            !root.GetProperty("result").TryGetProperty("value", out var value))
            return (false, default);
        return (true, value);
    }
    public async Task<JsonElement> Eval(string expression)
    {
        var (ok, value) = await TryEval(expression);
        if (!ok)
            throw new LensException("페이지가 바뀌었습니다. 다시 시도하세요.");
        return value;
    }
    public async Task<PickResult?> Take()
    {
        var raw = await Eval("LensPick.take()");
        return raw.ValueKind == JsonValueKind.Null ? null : raw.Deserialize<PickResult>(Wire.Json);
    }
    public async Task<PickResult> Locate(Anchor a, bool focus = false, bool checkAuth = false)
    {
        var data = JsonSerializer.Serialize(a, Wire.Json);
        var expr = "LensPick.resolve(" + data + "," + (focus ? "true" : "false") + ",true," + (checkAuth ? "true" : "false") + ")";
        var (ok, raw) = await TryEval(expr);
        if (!ok && !scriptLoaded)
        {
            await Eval(code.Value + "\n;true");
            scriptLoaded = true;
            FallbackInjected = true;
            raw = await Eval(expr);
        }
        else if (!ok)
            throw new LensException("페이지가 바뀌었습니다. 다시 시도하세요.");
        else
            scriptLoaded = true;
        return raw.Deserialize<PickResult>(Wire.Json) ?? new(null, null, "missing");
    }
    public async Task<(HealingCandidate[] Candidates, string DomDigest)> ExtractCandidates(Anchor target, int max = 12)
    {
        try
        {
            var data = JsonSerializer.Serialize(target, Wire.Json);
            var expr = $"LensPick.extractCandidates({data},{Math.Clamp(max, 1, 12)})";
            var (ok, raw) = await TryEval(expr);
            if (!ok && !scriptLoaded)
            {
                await Eval(code.Value + "\n;true");
                scriptLoaded = true;
                FallbackInjected = true;
                (ok, raw) = await TryEval(expr);
            }
            if (!ok || raw.ValueKind != JsonValueKind.Object)
                return ([], "");
            var digest = raw.TryGetProperty("domDigest", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString() ?? ""
                : "";
            if (digest.Length > 32)
                digest = digest[..32];
            if (!raw.TryGetProperty("candidates", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return ([], digest);
            var list = arr.Deserialize<HealingCandidate[]>(Wire.Json) ?? [];
            return (list.Where(c => c?.Valid() == true).Take(12).ToArray(), digest);
        }
        catch (Exception)
        {
            return ([], "");
        }
    }
    public static async Task<byte[]> Capture(CoreWebView2 page, Clip area)
    {
        if (!area.Safe())
            throw new LensException("영역의 위치나 크기를 확인하세요.");
        var request = JsonSerializer.Serialize(new
        {
            format = "png",
            fromSurface = true,
            captureBeyondViewport = true,
            clip = new
            {
                x = area.X,
                y = area.Y,
                width = area.Width,
                height = area.Height,
                scale = Math.Clamp(Math.Min(640 / area.Width, 400 / area.Height), 1, 3)
            }
        });
        var result = await page.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", request)
            .WaitAsync(TimeSpan.FromSeconds(8));
        using var data = JsonDocument.Parse(result);
        return data.RootElement.GetProperty("data").GetBytesFromBase64();
    }
}
