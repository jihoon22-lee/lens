using System.Windows.Input;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class FeedWizardWindow : Window
{
    readonly Workspace space;
    readonly ComboBox kindBox;
    readonly TextBox urlBox, pointerBox, fieldsBox, nameBox, groupBox, intervalBox;
    readonly StackPanel jsonOptions;
    readonly Border preview;
    readonly TextBlock statusText;
    readonly Button testBtn, saveBtn;
    Reading? testedReading;
    string testedUrl = "";
    SourceKind testedKind = SourceKind.Json;
    FeedSource? testedFeed;

    public Guid? SavedId { get; private set; }

    public FeedWizardWindow(Workspace space)
    {
        this.space = space;
        Frame(this, "JSON · RSS 피드 위젯 추가 · lens", 660, 610);
        MinWidth = 560;
        MinHeight = 510;

        kindBox = Choice("피드 종류", ["JSON API (단일 수치 · 배열)", "RSS · Atom 피드 (목록)"], 0);
        urlBox = new TextBox { Text = "" }.Named("피드 주소");
        pointerBox = new TextBox { Text = "/" }.Named("JSON 경로");
        fieldsBox = new TextBox { Text = "" }.Named("배열 표시 필드");
        nameBox = new TextBox { Text = "", MaxLength = 180 }.Named("피드 위젯 이름");
        groupBox = new TextBox { Text = "", MaxLength = 60 }.Named("피드 그룹");
        intervalBox = new TextBox { Text = "5", MaxLength = 4 }.Named("피드 갱신 주기");
        statusText = Txt("주소를 입력하고 미리보기 테스트를 눌러 응답을 확인하세요.", 12, "Soft", wrap: true);
        preview = Box(Txt("테스트 결과가 여기에 표시됩니다.", 12, "Muted").Marg(12), "SurfaceSubtle", 4, 10, "Line");
        preview.MinHeight = 124;
        preview.MaxHeight = 165;

        jsonOptions = Col(
            Field("JSON Pointer 경로 (예: /rates/KRW, /items/0/price)", pointerBox),
            Field("배열 표시 필드 (선택, 쉼표 구분 · 예: title,price)", fieldsBox));

        kindBox.SelectionChanged += (_, _) =>
        {
            jsonOptions.Visibility = kindBox.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            InvalidateTest();
        };
        urlBox.TextChanged += (_, _) => InvalidateTest();
        pointerBox.TextChanged += (_, _) => InvalidateTest();
        fieldsBox.TextChanged += (_, _) => InvalidateTest();

        testBtn = Btn("미리보기 테스트", () => RunAsync(this, TestFeedAsync), "Quiet", "\uE72C");
        saveBtn = Btn("바탕화면에 추가", Save, "Primary", "\uE710");
        saveBtn.IsEnabled = false;
        var cancel = Btn("취소", Close);
        cancel.IsCancel = true;

        var urlRow = Line(urlBox.Marg(right: 8), right: testBtn);
        var metaRow = Line(Field("위젯 이름", nameBox).Marg(right: 10, bottom: 0),
            right: Row(Field("그룹  ·  선택", groupBox).WidthOf(150).Marg(right: 10, bottom: 0),
                Field("주기 (분)", intervalBox).WidthOf(84).Marg(bottom: 0)));
        var policyNote = Txt(space.Options.AllowPrivateFeeds
            ? "읽기 전용 GET 요청 · 브라우저 프로세스 0개 · 설정에서 로컬/사설망 피드가 허용되어 있습니다."
            : "읽기 전용 GET 요청 · 브라우저 프로세스 0개 · 공개 웹 주소만 허용됩니다 (로컬/사설망은 설정에서 켜기).", 11, "Muted", wrap: true);

        var content = Col(
            Txt("초경량 JSON · RSS 피드 추가", 21, "Ink", true).Marg(bottom: 14),
            Section("피드 소스",
                Field("종류", kindBox),
                Field("주소 (http/https)", urlRow),
                jsonOptions,
                policyNote),
            Section("미리보기 및 저장",
                statusText.Marg(bottom: 8),
                preview.Marg(bottom: 12),
                metaRow).Marg(top: 12));

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && saveBtn.IsEnabled)
            {
                e.Handled = true;
                Save();
            }
        };

        Content = Line(Scroll(content.Marg(right: 6)),
            bottom: Line(new Border(), right: Row(cancel.Marg(right: 8), saveBtn)).Marg(top: 14)).Marg(22, 18, 18, 18);
        Loaded += (_, _) => urlBox.Focus();
    }

    SourceKind SelectedKind => kindBox.SelectedIndex == 0 ? SourceKind.Json : SourceKind.Feed;

    void InvalidateTest()
    {
        testedReading = null;
        saveBtn.IsEnabled = false;
    }

    async Task TestFeedAsync()
    {
        if (!TryUrl(urlBox.Text, out var url))
        {
            statusText.Text = "http 또는 https 웹 주소를 입력하세요.";
            return;
        }
        urlBox.Text = url;
        var kind = SelectedKind;
        var feed = kind == SourceKind.Json
            ? new FeedSource { Pointer = pointerBox.Text.Trim(), Fields = fieldsBox.Text.Trim() }
            : new FeedSource();
        if (kind == SourceKind.Json && (feed.Pointer.Length == 0 || !feed.Pointer.StartsWith('/')))
        {
            statusText.Text = "JSON 경로는 /로 시작해야 합니다. 예: /data/price";
            return;
        }
        testBtn.IsEnabled = false;
        saveBtn.IsEnabled = false;
        statusText.Text = "피드를 불러오는 중…";
        try
        {
            var result = await space.Feeds.TestAsync(url, kind, feed, 10, space.Options.AllowPrivateFeeds);
            if (result.Reading == null || !result.Reading.Valid())
            {
                statusText.Text = result.Error.Length > 0 ? result.Error : "응답을 해석하지 못했습니다.";
                preview.Child = Txt("미리보기를 불러오지 못했습니다.", 12, "Warning").Marg(12);
                return;
            }
            testedReading = result.Reading;
            testedUrl = url;
            testedKind = kind;
            testedFeed = feed;
            if (string.IsNullOrWhiteSpace(nameBox.Text))
                nameBox.Text = result.Reading.Caption.Length > 0 ? result.Reading.Caption : Host(url);
            var draft = BuildWidget(result.Reading);
            var snap = new Snapshot(result.Reading, [], [], [], DateTimeOffset.UtcNow);
            preview.Child = WidgetBody.Build(draft, new Observation { Last = snap }, miniature: true);
            statusText.Text = result.Reading.Kind == "list"
                ? $"연결 확인 완료 · {result.Reading.Rows.Length}행 × {result.Reading.Headers.Length}열"
                : $"연결 확인 완료 · 값: {result.Reading.Text}";
            saveBtn.IsEnabled = true;
        }
        finally { testBtn.IsEnabled = true; }
    }

    Widget BuildWidget(Reading reading)
    {
        _ = int.TryParse(intervalBox.Text, out int interval);
        var anchor = FeedParser.MakeAnchor(testedKind, reading);
        var widgetName = string.IsNullOrWhiteSpace(nameBox.Text) ? Host(testedUrl) : nameBox.Text.Trim();
        return new Widget
        {
            Name = widgetName[..Math.Min(180, widgetName.Length)],
            Group = groupBox.Text.Trim(),
            Url = testedUrl,
            Source = testedKind,
            Feed = testedFeed,
            Target = anchor,
            Interval = interval is >= 1 and <= 1440 ? interval : 5,
            Compact = true,
            Limit = 8,
            Layout = new Position
            {
                Width = reading.Kind == "list" ? 380 : 300,
                Height = reading.Kind == "list" ? 230 : 145
            }
        };
    }

    void Save()
    {
        if (testedReading == null)
            return;
        try
        {
            if (!int.TryParse(intervalBox.Text, out int interval) || interval is < 1 or > 1440)
                throw new InvalidDataException("갱신 주기는 1~1,440분 사이 숫자로 입력하세요.");
            var widget = BuildWidget(testedReading) with { Interval = interval };
            widget.Check();
            var snap = new Snapshot(testedReading, [], [], [], DateTimeOffset.UtcNow);
            space.AddOrEdit(widget, snap, reset: true);
            SavedId = widget.Id;
            DialogResult = true;
        }
        catch (InvalidDataException ex) { statusText.Text = ex.Message; }
        catch (Exception) { statusText.Text = "피드 위젯을 저장할 수 없습니다."; }
    }
}
