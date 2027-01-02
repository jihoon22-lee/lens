using System.Windows.Input;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class FeedWizardWindow : Window
{
    readonly Workspace space;
    readonly ComboBox kindBox, rssHubRecipeBox;
    readonly TextBox urlBox, pointerBox, fieldsBox, nameBox, groupBox, intervalBox, rssHubBaseBox, formulaExprBox, formulaUnitBox, pushExpectedBox, pushUnitBox;
    readonly StackPanel jsonOptions, rssHubOptions, rssHubParamPanel, formulaOptions, pushOptions;
    readonly List<(RecipeParam Param, TextBox Box)> rssHubParamBoxes = [];
    readonly Dictionary<string, Guid> formulaBindings = new(StringComparer.Ordinal);
    readonly Border preview;
    readonly TextBlock statusText;
    readonly Button testBtn, saveBtn;
    Reading? testedReading;
    string testedUrl = "";
    SourceKind testedKind = SourceKind.Json;
    FeedSource? testedFeed;
    FormulaSource? testedFormula;
    PushSourceConfig? testedPush;

    public Guid? SavedId { get; private set; }

    public FeedWizardWindow(Workspace space)
    {
        this.space = space;
        Frame(this, "JSON · RSS 피드 위젯 추가 · lens", 660, 610);
        MinWidth = 560;
        MinHeight = 510;

        kindBox = Choice("피드 종류", ["JSON API (단일 수치 · 배열)", "RSS · Atom 피드 (목록)", "RSSHub 레시피 (템플릿)", "수식 위젯 (다른 위젯 조합)", "로컬 Push 센서 (스크립트 · CI)"], 0);
        rssHubRecipeBox = Choice("RSSHub 레시피", RssHubTemplate.BuiltIn.Select(r => r.Title).ToArray(), 0);
        rssHubBaseBox = new TextBox { Text = space.Options.RssHubBaseUrl }.Named("RSSHub 서버 주소");
        rssHubParamPanel = Col();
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
        rssHubOptions = Col(
            Field("RSSHub 인스턴스 주소 (설정에서 기본값 지정 가능)", rssHubBaseBox),
            Field("레시피 템플릿", rssHubRecipeBox),
            rssHubParamPanel);
        rssHubOptions.Visibility = Visibility.Collapsed;

        formulaExprBox = new TextBox { Text = "", MaxLength = 512 }.Named("수식 표현식");
        formulaUnitBox = new TextBox { Text = "", MaxLength = 16 }.WidthOf(96).Named("수식 표시 단위");
        var aliasPanel = new WrapPanel();
        var numericWidgets = space.Widgets
            .Where(w => w.Target.Kind == "value" || w.Rule.HasCellTarget)
            .OrderBy(w => w.Name)
            .Take(16)
            .ToArray();
        for (int i = 0; i < numericWidgets.Length; i++)
        {
            var alias = "w" + (i + 1);
            var target = numericWidgets[i];
            formulaBindings[alias] = target.Id;
            var chip = Btn($"{alias}: {target.Name}", () =>
            {
                formulaExprBox.Text = (formulaExprBox.Text.Length > 0 ? formulaExprBox.Text + " " : "") + $"w(\"{alias}\")";
                formulaExprBox.Focus();
            }, "Quiet");
            chip.MinHeight = 26;
            chip.Padding = new Thickness(8, 3, 8, 3);
            chip.FontSize = 11;
            aliasPanel.Children.Add(chip.Marg(right: 4, bottom: 4));
        }
        formulaOptions = Col(
            Field("사용 가능한 위젯 별칭 (클릭해 삽입)", numericWidgets.Length > 0 ? (UIElement)aliasPanel : Txt("참조할 숫자형 위젯이 없습니다.", 12, "Muted")),
            Line(Field("수식 (예: round(w(\"w1\") * w(\"w2\"), 0))", formulaExprBox).Marg(right: 10, bottom: 0),
                right: Field("단위", formulaUnitBox).Marg(bottom: 0)),
            Txt("허용 연산: + - * / ( ) 비교 · 함수: min, max, avg, sum, abs, round, clamp, delta(\"w1\")", 11, "Muted", wrap: true).Marg(top: 6));
        formulaOptions.Visibility = Visibility.Collapsed;
        formulaExprBox.TextChanged += (_, _) => InvalidateTest();
        formulaUnitBox.TextChanged += (_, _) => InvalidateTest();

        pushExpectedBox = new TextBox { Text = "60", MaxLength = 5 }.WidthOf(96).Named("기대 수신 간격");
        pushUnitBox = new TextBox { Text = "", MaxLength = 16 }.WidthOf(96).Named("표시 단위");
        pushOptions = Col(
            Row(Field("신호 대기 허용 간격 (분)", pushExpectedBox).Marg(right: 12, bottom: 0),
                Field("표시 단위", pushUnitBox).Marg(bottom: 0)),
            Txt("저장 시 이 위젯 전용 256비트 토큰이 1회 발급됩니다. Named Pipe 또는 루프백 POST /v1/push로 값을 보낼 수 있습니다.", 11, "Muted", wrap: true).Marg(top: 6));
        pushOptions.Visibility = Visibility.Collapsed;

        void RebuildRecipeParams()
        {
            rssHubParamBoxes.Clear();
            rssHubParamPanel.Children.Clear();
            var recipe = RssHubTemplate.BuiltIn[Math.Clamp(rssHubRecipeBox.SelectedIndex, 0, RssHubTemplate.BuiltIn.Length - 1)];
            rssHubParamPanel.Children.Add(Txt(recipe.Description, 11, "Muted", wrap: true).Marg(bottom: 8));
            foreach (var p in recipe.Params)
            {
                var box = new TextBox { Text = p.Placeholder }.Named(p.Label);
                box.TextChanged += (_, _) => SyncRecipeUrl();
                rssHubParamBoxes.Add((p, box));
                rssHubParamPanel.Children.Add(Field(p.Label, box));
            }
            intervalBox.Text = recipe.DefaultIntervalMinutes.ToString();
            SyncRecipeUrl();
        }
        void SyncRecipeUrl()
        {
            if (kindBox.SelectedIndex != 2)
                return;
            var recipe = RssHubTemplate.BuiltIn[Math.Clamp(rssHubRecipeBox.SelectedIndex, 0, RssHubTemplate.BuiltIn.Length - 1)];
            var values = rssHubParamBoxes.ToDictionary(x => x.Param.Key, x => x.Box.Text);
            if (RssHubTemplate.TryBuildUrl(rssHubBaseBox.Text, recipe, values, out var built, out var err))
            {
                urlBox.Text = built;
                statusText.Text = "완성된 RSSHub 주소입니다. 미리보기 테스트를 눌러 응답을 확인하세요.";
            }
            else if (rssHubBaseBox.Text.Trim().Length > 0)
                statusText.Text = err;
        }
        rssHubRecipeBox.SelectionChanged += (_, _) => { RebuildRecipeParams(); InvalidateTest(); };
        rssHubBaseBox.TextChanged += (_, _) => { SyncRecipeUrl(); InvalidateTest(); };

        kindBox.SelectionChanged += (_, _) =>
        {
            jsonOptions.Visibility = kindBox.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
            rssHubOptions.Visibility = kindBox.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
            formulaOptions.Visibility = kindBox.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
            pushOptions.Visibility = kindBox.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
            if (kindBox.SelectedIndex == 2)
                RebuildRecipeParams();
            if (kindBox.SelectedIndex == 4)
            {
                testedKind = SourceKind.Push;
                testedUrl = Wire.PushUrl;
                testedReading = new Reading { Clip = new Clip(0, 0, 300, 120), Kind = "value", Text = "대기 중", Caption = "로컬 센서" };
                if (saveBtn != null)
                    saveBtn.IsEnabled = true;
                statusText.Text = "바로 저장할 수 있습니다. 저장 후 전용 토큰이 표시됩니다.";
            }
            else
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
                rssHubOptions,
                formulaOptions,
                pushOptions,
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

    SourceKind SelectedKind => kindBox.SelectedIndex switch
    {
        0 => SourceKind.Json,
        3 => SourceKind.Formula,
        4 => SourceKind.Push,
        _ => SourceKind.Feed
    };

    void InvalidateTest()
    {
        testedReading = null;
        testedFormula = null;
        testedPush = null;
        saveBtn.IsEnabled = false;
    }

    async Task TestFeedAsync()
    {
        if (kindBox.SelectedIndex == 3)
        {
            var expr = formulaExprBox.Text.Trim();
            if (!Formula.TryValidate(expr, out var aliases, out var fErr))
            {
                statusText.Text = fErr;
                preview.Child = Txt(fErr, 12, "Warning", wrap: true).Marg(12);
                return;
            }
            var usedBindings = new Dictionary<string, Guid>(StringComparer.Ordinal);
            var evalValues = new Dictionary<string, FormulaBindingValue>(StringComparer.Ordinal);
            foreach (var alias in aliases)
            {
                if (!formulaBindings.TryGetValue(alias, out var wid) || space.Find(wid) is not { } srcW)
                {
                    statusText.Text = $"알 수 없는 별칭입니다: {alias}";
                    return;
                }
                usedBindings[alias] = wid;
                var obs = space.Last(wid);
                decimal? num = obs.Last == null ? null : srcW.Target.Kind == "value"
                    ? Comparison.Number(obs.Last.Reading.Text)
                    : srcW.Rule.HasCellTarget ? Comparison.TargetCellNumber(srcW, obs.Last.Reading) : null;
                var delta = obs.Trend.Length >= 2 ? obs.Trend[^1] - obs.Trend[^2] : 0m;
                evalValues[alias] = new FormulaBindingValue(num, delta, num.HasValue && obs.Error.Length == 0);
            }
            var eval = Formula.Evaluate(expr, evalValues);
            if (eval.Value is not decimal result)
            {
                statusText.Text = eval.Error;
                preview.Child = Txt(eval.Error, 12, "Warning", wrap: true).Marg(12);
                return;
            }
            var unit = formulaUnitBox.Text.Trim();
            var formatted = result.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture) + unit;
            var reading = new Reading
            {
                Clip = new Clip(0, 0, 300, 120),
                Kind = "value",
                Text = formatted.Length <= 250 ? formatted : formatted[..250],
                Caption = string.IsNullOrWhiteSpace(nameBox.Text) ? "수식 위젯" : nameBox.Text.Trim()
            };
            testedReading = reading;
            testedUrl = Wire.FormulaUrl;
            testedKind = SourceKind.Formula;
            testedFeed = null;
            testedFormula = new FormulaSource { Expression = expr, Bindings = usedBindings, Unit = unit };
            if (string.IsNullOrWhiteSpace(nameBox.Text))
                nameBox.Text = "수식 위젯";
            var draft = BuildWidget(reading);
            preview.Child = WidgetBody.Build(draft, new Observation { Last = new Snapshot(reading, [], [], [], DateTimeOffset.UtcNow) }, miniature: true);
            statusText.Text = $"계산 확인 완료 · 값: {reading.Text}";
            saveBtn.IsEnabled = true;
            return;
        }
        if (kindBox.SelectedIndex == 2)
        {
            var recipe = RssHubTemplate.BuiltIn[Math.Clamp(rssHubRecipeBox.SelectedIndex, 0, RssHubTemplate.BuiltIn.Length - 1)];
            var values = rssHubParamBoxes.ToDictionary(x => x.Param.Key, x => x.Box.Text);
            if (!RssHubTemplate.TryBuildUrl(rssHubBaseBox.Text, recipe, values, out var built, out var err))
            {
                statusText.Text = err;
                return;
            }
            urlBox.Text = built;
        }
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
        var anchor = testedKind switch
        {
            SourceKind.Formula => new Anchor { Tag = "formula", Kind = "value", AutoEligible = true, Attrs = new() { ["id"] = "formula" } },
            SourceKind.Push => new Anchor { Tag = "push", Kind = "value", AutoEligible = true, Attrs = new() { ["id"] = "push" } },
            _ => FeedParser.MakeAnchor(testedKind, reading)
        };
        var widgetName = string.IsNullOrWhiteSpace(nameBox.Text) ? Host(testedUrl) : nameBox.Text.Trim();
        return new Widget
        {
            Name = widgetName[..Math.Min(180, widgetName.Length)],
            Group = groupBox.Text.Trim(),
            Url = testedUrl,
            Source = testedKind,
            Feed = testedFeed,
            Formula = testedFormula,
            Push = testedPush,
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
            if (testedKind == SourceKind.Push)
            {
                _ = int.TryParse(pushExpectedBox.Text, out int expectedMin);
                testedPush = new PushSourceConfig
                {
                    ExpectedEveryMinutes = expectedMin is >= 1 and <= 10_080 ? expectedMin : 60,
                    RateLimitPerMinute = 6,
                    Unit = pushUnitBox.Text.Trim()
                };
            }
            var widget = BuildWidget(testedReading) with { Interval = interval };
            widget.Check();
            var snap = new Snapshot(testedReading, [], [], [], DateTimeOffset.UtcNow);
            space.AddOrEdit(widget, testedKind == SourceKind.Push ? null : snap, reset: true);
            if (testedKind == SourceKind.Push)
            {
                var token = space.RotatePushToken(widget);
                LensDialog.Alert(this, $"Push 위젯을 생성했습니다.\n\n위젯 ID: {widget.Id:N}\n전용 토큰(지금만 표시):\n{token}", warn: false, title: "Push 토큰 발급");
            }
            SavedId = widget.Id;
            DialogResult = true;
        }
        catch (InvalidDataException ex) { statusText.Text = ex.Message; }
        catch (Exception) { statusText.Text = "피드 위젯을 저장할 수 없습니다."; }
    }
}
