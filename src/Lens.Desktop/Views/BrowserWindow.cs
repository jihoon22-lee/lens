using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Wpf;
using Lens.Desktop.Browser;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class BrowserWindow : Window
{
    readonly Workspace space;
    readonly Widget? existing;
    readonly Action<Guid>? onAdded;
    readonly WebView2 page = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    readonly TextBox address;
    readonly TextBlock status;
    readonly TextBlock zoomLabel;
    readonly Button select;
    readonly CheckBox keepOpen;
    readonly JsonTrafficObserver traffic = new();
    PageTools? tools;
    CoreWebView2? web;
    bool picking, reading, closing;
    int generation;
    bool highlight, reselect;
    public Guid? SavedId { get; private set; }
    public string? VisitedUrl { get; private set; }
    public bool NotifiedAdded { get; private set; }

    public BrowserWindow(Workspace workspace, string start, Widget? original = null, bool highlight = false,
        bool reselect = false, Action<Guid>? onAdded = null)
    {
        this.space = workspace;
        existing = original;
        this.highlight = highlight;
        this.reselect = reselect;
        this.onAdded = onAdded;
        Frame(this, "웹에서 선택 · lens", Math.Min(1220, SystemParameters.WorkArea.Width - 30),
            Math.Min(860, SystemParameters.WorkArea.Height - 30));
        MinWidth = Math.Min(680, Width);
        MinHeight = Math.Min(460, Height);

        status = Txt("브라우저 준비 중…", 12, "Soft");
        address = new TextBox { Text = start }.Named("페이지 주소");
        address.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Navigate(); e.Handled = true; } };
        var open = Tool("\uE751", "이동", Navigate);
        var back = Tool("\uE72B", "뒤로", () => { if (web?.CanGoBack == true) web.GoBack(); });
        var forward = Tool("\uE72A", "앞으로", () => { if (web?.CanGoForward == true) web.GoForward(); });
        var reload = Tool("\uE72C", "다시 열기", () => web?.Reload());
        var recent = Tool("\uE81C", "최근 주소", () => { });
        recent.Click += (_, _) => OpenRecentMenu(recent);
        zoomLabel = Txt("100%", 11, "Soft", true).Marg(2, 0, 2, 0);
        void SetZoom(double factor)
        {
            page.ZoomFactor = Math.Clamp(Math.Round(factor, 2), 0.5, 2.0);
            zoomLabel.Text = $"{Math.Round(page.ZoomFactor * 100)}%";
        }
        var zoomOut = Tool("\uE738", "축소", () => SetZoom(page.ZoomFactor - 0.15));
        var zoomIn = Tool("\uE710", "확대", () => SetZoom(page.ZoomFactor + 0.15));
        zoomLabel.Cursor = Cursors.Hand;
        zoomLabel.ToolTip = "클릭해 100%로 복원";
        zoomLabel.MouseLeftButtonUp += (_, _) => SetZoom(1.0);

        select = Btn("영역 선택", () => RunAsync(this, TogglePick), "Primary", "\uE7C3");
        select.IsEnabled = false;
        keepOpen = Toggle("추가 후 페이지 유지", false);
        keepOpen.ToolTip = "한 페이지에서 숫자·표·그래프를 연속으로 추가합니다.";
        keepOpen.Visibility = original == null ? Visibility.Visible : Visibility.Collapsed;

        var toolsRow = Line(address.Marg(6, 0, 2),
            left: Row(back, forward, reload, recent),
            right: Row(open.Marg(right: 6), zoomOut, zoomLabel, zoomIn.Marg(right: 8), select));
        var footer = Line(status, right: keepOpen);
        Content = Line(page, top: Box(toolsRow, "Card", 10, 0, "Stroke"), bottom: Box(footer, "Page", 9, 0, "Stroke"));

        timer.Tick += (_, _) => RunAsync(this, Poll);
        Loaded += (_, _) => RunAsync(this, Initialize);
        Closed += (_, _) => { closing = true; generation++; timer.Stop(); traffic.Dispose(); page.Dispose(); };
    }

    void OpenRecentMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu();
        var demo = new MenuItem { Header = "체험 페이지 (예제)" };
        demo.Click += (_, _) => { address.Text = Wire.Demo; Navigate(); };
        menu.Items.Add(demo);
        var urls = space.Options.RecentUrls;
        if (urls.Length > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var url in urls)
            {
                var item = new MenuItem { Header = Host(url) + "  ·  " + (url.Length > 60 ? url[..60] + "…" : url) };
                var target = url;
                item.Click += (_, _) => { address.Text = target; Navigate(); };
                menu.Items.Add(item);
            }
        }
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    async Task Initialize()
    {
        var env = await space.Renderer.EnvironmentAsync();
        if (closing)
            return;
        await page.EnsureCoreWebView2Async(env);
        if (closing)
            return;
        web = page.CoreWebView2;
        PageTools.Configure(web, true);
        traffic.Attach(web);
        web.SourceChanged += (_, _) =>
        {
            if (Wire.IsWeb(web.Source))
            {
                address.Text = web.Source;
                VisitedUrl = web.Source;
            }
        };
        web.NavigationStarting += (_, _) =>
        {
            generation++;
            tools = null;
            traffic.Clear();
            SelectionState(false);
            select.IsEnabled = false;
            status.Text = "페이지를 열고 있습니다…";
        };
        web.NavigationCompleted += (_, e) => RunAsync(this, () => Ready(e.IsSuccess));
        if (address.Text.Length > 0)
            Navigate();
        else
        {
            address.Focus();
            status.Text = "주소를 입력하고 Enter를 누르세요.";
        }
    }

    async Task Ready(bool success)
    {
        if (web == null || closing)
            return;
        if (!success || !Wire.IsWeb(web.Source))
        {
            status.Text = "웹페이지를 열 수 없습니다. 주소와 네트워크를 확인하세요.";
            return;
        }
        space.RememberUrl(web.Source);
        var stamp = generation;
        var helper = new PageTools(web);
        try
        {
            await helper.Attach();
        }
        catch { if (stamp == generation) status.Text = "이 페이지에서 선택할 수 없습니다. 다시 열어 주세요."; return; }
        if (stamp != generation || closing)
            return;
        tools = helper;
        select.IsEnabled = true;
        status.Text = "영역 선택으로 시작하세요. 클릭하거나 드래그해 조각을 만들 수 있습니다.";
        if (!highlight || existing == null || !Wire.SamePage(existing.Url, web.Source))
            return;
        highlight = false;
        if (reselect)
        {
            reselect = false;
            await TogglePick();
            return;
        }
        for (int i = 0; i < 10; i++)
        {
            await Task.Delay(300);
            if (stamp != generation || closing || picking)
                return;
            var focused = await helper.Locate(existing.Target, true);
            if (focused.Ready)
            {
                status.Text = "저장한 위치를 찾았습니다. 다른 영역을 골라 바꿀 수 있습니다.";
                return;
            }
        }
        status.Text = "저장한 영역을 확인하지 못했습니다. 로그인하거나 영역을 다시 선택해 주세요.";
    }

    void Navigate()
    {
        if (!TryUrl(address.Text, out var url))
        {
            status.Text = "http 또는 https 웹 주소를 입력하세요.";
            return;
        }
        address.Text = url;
        web?.Navigate(url);
    }

    void SelectionState(bool on)
    {
        picking = on;
        if (on)
            timer.Start();
        else
            timer.Stop();
        select.Content = on ? "선택 취소" : existing == null ? "영역 선택" : "영역 다시 선택";
    }

    async Task TogglePick()
    {
        if (tools == null)
            return;
        if (picking)
        {
            SelectionState(false);
            await tools.Eval("LensPick.cancel();true");
            status.Text = "선택을 취소했습니다.";
            return;
        }
        await tools.Eval("LensPick.begin()");
        page.Focus();
        SelectionState(true);
        status.Text = "클릭 또는 드래그  ·  + / − 범위 변경  ·  방향키 미세 조정  ·  Enter 미리보기  ·  Esc 취소";
    }

    async Task Poll()
    {
        if (!picking || tools == null || reading || web == null || closing)
            return;
        reading = true;
        var stamp = generation;
        try
        {
            var data = await tools.Take();
            if (data == null || stamp != generation || closing)
                return;
            SelectionState(false);
            if (!data.Ready)
            {
                status.Text = data.Error switch
                {
                    "cancelled" => "선택을 취소했습니다.",
                    "changed" => "선택 중 페이지 내용이 바뀌었습니다. 다시 선택해 주세요.",
                    _ => "영역이 너무 크거나 화면을 벗어났습니다. 범위를 조절해 주세요."
                };
                return;
            }
            var url = web.Source;
            if (!Wire.IsWeb(url))
                return;
            if (!data.Anchor!.CanRefresh)
            {
                status.Text = "대상을 구분할 수 없습니다. 고유한 제목이나 행 이름을 포함해 다시 선택하세요.";
                return;
            }
            var image = await PageTools.Capture(web, data.Reading!.Clip);
            if (stamp != generation || closing || url != web.Source)
                return;
            var sample = Images.Make(data.Reading, image);
            var found = await tools.Locate(data.Anchor!);
            if (!found.Ready || !found.Reading!.SameContent(data.Reading))
            {
                status.Text = "같은 영역을 고유하게 찾기 어렵습니다. 주변 제목이나 상위 요소까지 선택해 주세요.";
                return;
            }
            if (stamp != generation || closing || url != web.Source)
                return;
            JsonPromotionCandidate? jsonPromotion = null;
            if (existing == null && data.Reading.Kind is "value" or "list")
                jsonPromotion = await FindVerifiedJsonPromotionAsync(data.Reading);
            if (stamp != generation || closing || url != web.Source)
                return;
            var created = EditorWindow.Preview(this, space, url, data.Anchor!, sample, existing, jsonPromotion: jsonPromotion);
            if (created != null)
            {
                SavedId = created;
                if (existing == null && keepOpen.IsChecked == true)
                {
                    NotifiedAdded = true;
                    onAdded?.Invoke(created.Value);
                    var addedName = space.Find(created.Value)?.Name ?? "위젯";
                    status.Text = $"‘{addedName}’ 위젯을 추가했습니다. 이어서 다른 영역을 선택하거나 창을 닫으세요.";
                    await TogglePick();
                }
                else
                    Close();
            }
            else
                status.Text = "범위를 바꾸려면 영역 선택을 다시 누르세요.";
        }
        catch { if (stamp == generation && !closing) { SelectionState(false); status.Text = "선택을 읽지 못했습니다. 영역을 다시 골라 주세요."; } }
        finally { reading = false; }
    }

    async Task<JsonPromotionCandidate?> FindVerifiedJsonPromotionAsync(Reading reading)
    {
        foreach (var entry in traffic.Snapshot())
        {
            var match = JsonMatcher.Match(entry.Url, entry.Body, reading, 10);
            if (match == null)
                continue;
            try
            {
                var feed = new FeedSource { Pointer = match.JsonPointer, Fields = match.Fields };
                var verified = await space.Feeds.TestAsync(match.EndpointUrl, SourceKind.Json, feed, 10, space.Options.AllowPrivateFeeds);
                if (verified.Reading == null || !verified.Reading.Valid())
                    continue;
                if (verified.Reading.Kind != reading.Kind)
                    continue;
                if (reading.Kind == "value")
                {
                    var a = reading.Text.Trim();
                    var b = verified.Reading.Text.Trim();
                    var sameText = string.Equals(a, b, StringComparison.Ordinal);
                    var sameNum = Comparison.Number(a) is decimal na && Comparison.Number(b) is decimal nb && Math.Abs(na - nb) <= 0.0001m;
                    if (!sameText && !sameNum)
                        continue;
                }
                else if (verified.Reading.Rows.Length < Math.Min(3, reading.Rows.Length))
                    continue;
                return match with { MatchedReading = verified.Reading };
            }
            catch (Exception) { }
        }
        return null;
    }
}
