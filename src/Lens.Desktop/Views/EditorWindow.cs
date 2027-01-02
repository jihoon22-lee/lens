using System.Windows.Input;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class EditorWindow : Window
{
    readonly Workspace space;
    readonly Widget original;
    readonly Observation state;
    readonly Snapshot? snapshot;
    readonly bool reset;
    readonly TextBox name, group, minutes, limit, term, secondaryTerm, consecutive, cooldown, activeFrom, activeUntil;
    readonly TextBox? feedPointer, feedFields, formulaExpr, formulaUnit;
    readonly TextBox semanticPrompt, semanticMinConf;
    readonly CheckBox semanticEnabled, semanticSummarize, exposeToMcp;
    readonly List<(string Id, CheckBox Box)> channelBoxes = [];
    readonly ComboBox mode, rule, combinator, secondaryRule, sensitivity, cardStyle, accentColor;
    readonly ComboBox? targetRowBox, targetColBox;
    readonly CheckBox manual, top, showHeader, lockAspect, activeEnabled, silentAlert;
    readonly CheckBox[] dayBoxes = new CheckBox[7];
    readonly Border preview;
    readonly List<(int index, CheckBox box)> columns = [];
    readonly List<(string key, CheckBox box)> rowOptions = [];
    readonly string[] targetRowKeys = [];
    readonly string[] targetColNames = [];
    AlertType[] alerts;
    readonly AlertType[] secondaryAlerts;
    readonly TextBlock error;
    readonly Button save;
    readonly JsonPromotionCandidate? jsonPromotion;
    bool previewMiniature;
    public Widget? Result { get; private set; }

    public EditorWindow(Workspace space, Widget draft, Snapshot? capture = null, bool reset = false, bool imported = false,
        JsonPromotionCandidate? jsonPromotion = null)
    {
        this.space = space;
        original = draft;
        this.reset = reset;
        this.jsonPromotion = jsonPromotion;
        snapshot = capture;
        state = capture == null ? space.Last(draft.Id) : new Observation { Last = capture };
        bool editing = space.Find(draft.Id) != null;
        Frame(this, editing ? "위젯 설정 · lens" : "위젯 추가 · lens", 790, draft.Target.Kind == "list" ? 720 : 595);
        MinHeight = Math.Min(535, Height);
        MinWidth = Math.Min(710, Width);
        var isArea = draft.Target.Kind == "area";
        var isList = draft.Target.Kind == "list";
        var isFeed = draft.Source != SourceKind.Web;
        name = new TextBox { Text = draft.Name, MaxLength = 180 }.Named("위젯 이름");
        group = new TextBox { Text = draft.Group, MaxLength = 60 }.Named("그룹");
        minutes = new TextBox { Text = draft.Interval.ToString(), MaxLength = 4 }.Named("갱신 주기");
        limit = new TextBox { Text = draft.Limit.ToString(), MaxLength = 3 }.Named("표시 행 수");
        mode = Choice("보기", isArea ? ["원본 영역"] : isFeed ? ["간결하게"] : ["원본 모양", "간결하게"], isFeed ? 0 : draft.Compact ? 1 : 0);
        if (isFeed)
            mode.IsEnabled = false;
        if (draft.Source == SourceKind.Json)
        {
            feedPointer = new TextBox { Text = draft.Feed?.Pointer ?? "/", MaxLength = 512 }.Named("JSON 경로");
            feedFields = new TextBox { Text = draft.Feed?.Fields ?? "", MaxLength = 256 }.Named("배열 표시 필드");
        }
        if (draft.Source == SourceKind.Formula)
        {
            formulaExpr = new TextBox { Text = draft.Formula?.Expression ?? "", MaxLength = 512 }.Named("수식");
            formulaUnit = new TextBox { Text = draft.Formula?.Unit ?? "", MaxLength = 16 }.WidthOf(96).Named("표시 단위");
        }
        var sem = draft.Rule.Semantic ?? new SemanticAlertConfig();
        semanticEnabled = Switch("로컬 AI 시맨틱 알림 사용 (옵트인 · 루프백 전용)", sem.Enabled);
        semanticPrompt = new TextBox { Text = sem.Prompt, MaxLength = 240 }.Named("시맨틱 알림 조건");
        semanticMinConf = new TextBox { Text = sem.MinConfidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), MaxLength = 4 }.WidthOf(76).Named("최소 신뢰도");
        semanticSummarize = Switch("변경 기록 1줄 한국어 요약 생성", sem.SummarizeChanges);
        exposeToMcp = Switch("MCP(로컬 AI 에이전트)에 읽기 전용으로 노출", draft.ExposeToMcp);
        manual = Toggle("Chrome에서 직접 보낼 때만 갱신", draft.DirectOnly);
        top = Switch("항상 위에 고정", draft.Layout.Top);
        showHeader = Switch("원본 모양에 제목바 표시", draft.Style.ShowHeader);
        lockAspect = Switch("크기 조절 시 비율 유지", draft.Style.LockAspect);
        cardStyle = Choice("카드 스타일", ["기본 카드", "미니멀 테두리", "반투명 글래스"], (int)draft.Style.Card);
        string[] accentKeys = ["", "teal", "blue", "amber", "rose", "violet", "slate"];
        accentColor = Choice("강조 색상", ["기본 (민트)", "청록", "파랑", "호박", "로즈", "보라", "슬레이트"],
            Math.Max(0, Array.IndexOf(accentKeys, draft.Style.Accent)));
        var schedule = draft.ActiveHours ?? new ActiveSchedule();
        activeEnabled = Switch("지정 시간대에만 자동 갱신", schedule.Enabled);
        activeFrom = new TextBox { Text = schedule.From.ToString("HH:mm"), MaxLength = 5 }.WidthOf(96).Named("활성 시작 시각");
        activeUntil = new TextBox { Text = schedule.Until.ToString("HH:mm"), MaxLength = 5 }.WidthOf(96).Named("활성 종료 시각");
        string[] dayNames = ["일", "월", "화", "수", "목", "금", "토"];
        var dayRow = new WrapPanel();
        for (int d = 0; d < 7; d++)
        {
            var box = Toggle(dayNames[d], (schedule.DaysMask & (1 << d)) != 0);
            dayBoxes[d] = box;
            dayRow.Children.Add(box.Marg(right: 8));
        }
        var scheduleExpander = new Expander
        {
            Header = "활성 갱신 시간대  ·  선택",
            IsExpanded = schedule.Enabled,
            Content = Col(
                activeEnabled,
                dayRow.Marg(top: 8),
                Row(activeFrom, Txt("부터", 12, "Soft").Marg(8, 0, 12), activeUntil, Txt("까지", 12, "Soft").Marg(8)).Marg(top: 8),
                Txt("비활성 시간대에는 자동 갱신을 쉬고 ‘예약 대기’로 표시됩니다.", 11, "Muted", wrap: true).Marg(top: 6)).Marg(top: 6)
        };
        scheduleExpander.SetResourceReference(ForegroundProperty, "Soft");
        static string AlertLabel(AlertType a, bool areaMode) => a switch
        {
            AlertType.Change => areaMode ? "화면이 달라지면" : "내용이 바뀌면",
            AlertType.NewRow => "새 행이 보이면",
            AlertType.RowRemoved => "행이 사라지면",
            AlertType.Appears => "문구가 나타나면",
            AlertType.Disappears => "문구가 사라지면",
            AlertType.AtMost => "숫자가 기준 이하로",
            AlertType.AtLeast => "숫자가 기준 이상으로",
            AlertType.Increase => "숫자가 올라가면",
            AlertType.Decrease => "숫자가 내려가면",
            AlertType.DeltaAtLeast => "변화량이 기준 이상이면",
            AlertType.PercentChange => "변화율(%)이 기준 이상이면",
            AlertType.Anomaly => "이상 징후 감지 (EWMA · 계절성)",
            _ => "알림 끄기"
        };
        AlertType[] AlertsFor(bool cellTargeted) => isArea
            ? [AlertType.None, AlertType.Change]
            : isList && !cellTargeted
                ? [AlertType.None, AlertType.Change, AlertType.NewRow, AlertType.RowRemoved, AlertType.Appears, AlertType.Disappears]
                : [AlertType.None, AlertType.Change, AlertType.AtMost, AlertType.AtLeast, AlertType.Increase, AlertType.Decrease,
                    AlertType.DeltaAtLeast, AlertType.PercentChange, AlertType.Anomaly, AlertType.Appears, AlertType.Disappears];

        UIElement? cellTargetExpander = null;
        if (isList)
        {
            var sampleReading = state.Last?.Reading;
            var headerCandidates = (sampleReading?.Headers.Length > 0 ? sampleReading.Headers : draft.Target.Headers)
                .Where(h => !string.IsNullOrWhiteSpace(h))
                .Concat(string.IsNullOrEmpty(draft.Rule.TargetColumn) ? Array.Empty<string>() : new[] { draft.Rule.TargetColumn })
                .Distinct()
                .ToArray();
            var rowCandidates = (sampleReading?.Rows.Select(r => Comparison.RowKey(draft, sampleReading, r)).Where(k => k.Length > 0) ?? Array.Empty<string>())
                .Concat(string.IsNullOrEmpty(draft.Rule.TargetRowKey) ? Array.Empty<string>() : new[] { draft.Rule.TargetRowKey })
                .Distinct()
                .Take(100)
                .ToArray();
            if (headerCandidates.Length > 0 && rowCandidates.Length > 0)
            {
                targetRowKeys = ["", .. rowCandidates];
                targetColNames = ["", .. headerCandidates];
                var rowLabels = new[] { "표 전체 (미사용)" }.Concat(rowCandidates).ToArray();
                var colLabels = new[] { "표 전체 (미사용)" }.Concat(headerCandidates).ToArray();
                targetRowBox = Choice("감시 행", rowLabels, Math.Max(0, Array.IndexOf(targetRowKeys, draft.Rule.TargetRowKey)));
                targetColBox = Choice("감시 열", colLabels, Math.Max(0, Array.IndexOf(targetColNames, draft.Rule.TargetColumn)));
                var exp = new Expander
                {
                    Header = "특정 행 · 열 숫자 감시  ·  선택",
                    IsExpanded = draft.Rule.HasCellTarget,
                    Content = Col(
                        Line(Field("행 이름", targetRowBox).Marg(right: 10, bottom: 0), right: Field("열 제목", targetColBox).WidthOf(180).Marg(bottom: 0)),
                        Txt("행과 열을 모두 고르면 해당 셀의 숫자 조건(이상/이하/증감/변화율)과 90일 추이를 추적합니다.", 11, "Muted", wrap: true).Marg(top: 6)).Marg(top: 6)
                };
                exp.SetResourceReference(ForegroundProperty, "Soft");
                cellTargetExpander = exp.Marg(bottom: 10);
            }
        }
        bool HasSelectedCellTarget() =>
            targetRowBox != null && targetColBox != null &&
            targetRowBox.SelectedIndex > 0 && targetColBox.SelectedIndex > 0;

        alerts = AlertsFor(draft.Rule.HasCellTarget);
        rule = Choice("변경 알림", alerts.Select(a => AlertLabel(a, isArea)).ToArray(), Math.Max(0, Array.IndexOf(alerts, draft.Rule.Mode)));
        term = new TextBox { Text = draft.Rule.Term, MaxLength = 128 }.Named("알림 값");
        var criteriaLabel = Txt("기준 숫자 또는 문구", 12, "Soft", true).Marg(bottom: 6);
        var criteria = Col(criteriaLabel, term).Marg(bottom: 12);
        secondaryAlerts = isArea
            ? [AlertType.Change]
            : [AlertType.Change, AlertType.AtMost, AlertType.AtLeast, AlertType.Increase, AlertType.Decrease,
                AlertType.DeltaAtLeast, AlertType.PercentChange, AlertType.Appears, AlertType.Disappears];
        combinator = Choice("복합 조건", ["단일 조건", "AND (모두 충족)", "OR (하나 이상 충족)"], (int)draft.Rule.Combinator);
        secondaryRule = Choice("보조 조건", secondaryAlerts.Select(a => AlertLabel(a, isArea)).ToArray(),
            Math.Max(0, Array.IndexOf(secondaryAlerts, draft.Rule.Secondary?.Mode ?? AlertType.Decrease)));
        secondaryTerm = new TextBox { Text = draft.Rule.Secondary?.Term ?? "", MaxLength = 128 }.Named("보조 알림 값");
        var secondaryTermLabel = Txt("보조 기준 값", 12, "Soft", true).Marg(bottom: 6);
        var secondaryTermField = Col(secondaryTermLabel, secondaryTerm).Marg(bottom: 10);
        var secondaryPanel = Col(Field("보조 조건", secondaryRule), secondaryTermField);
        silentAlert = Switch("조용한 알림 (소리 없이 알림 센터에 표시)", draft.Rule.Priority == AlertPriority.Silent);
        sensitivity = Choice("시각 변화 민감도", ["보통 (권장)", "민감 (작은 변화 감지)", "둔감 (큰 변화만 감지)"], draft.Rule.Sensitivity switch
        {
            VisualSensitivity.High => 1,
            VisualSensitivity.Low => 2,
            _ => 0
        });
        var sensitivityField = Field("시각 변화 민감도", sensitivity);
        consecutive = new TextBox { Text = draft.Rule.Consecutive.ToString(), MaxLength = 2 }.Named("연속 확인 횟수");
        cooldown = new TextBox { Text = draft.Rule.CooldownMinutes.ToString(), MaxLength = 4 }.Named("재알림 제한 시간");
        var advanced = new Expander
        {
            Header = "알림 세부 설정",
            IsExpanded = draft.Rule.Consecutive != 1 || draft.Rule.CooldownMinutes > 0 ||
                draft.Rule.Combinator != AlertCombinator.None || draft.Rule.Priority == AlertPriority.Silent,
            Content = Col(
                Field("연속 확인 (1~10회)", consecutive),
                Field("재알림 제한 (0~1,440분)", cooldown),
                Field("복합 조건", combinator),
                secondaryPanel,
                silentAlert.Marg(top: 4, bottom: 8),
                Txt("변경된 상태가 연속으로 확인되면 한 번 알립니다. 제한 시간에도 변경 기록은 남습니다.", 12, "Muted", wrap: true)).Marg(top: 8, bottom: 6)
        };
        advanced.SetResourceReference(ForegroundProperty, "Soft");
        void RuleState()
        {
            var selected = SelectedAlert();
            advanced.Visibility = selected == AlertType.None ? Visibility.Collapsed : Visibility.Visible;
            criteria.Visibility = selected is AlertType.AtLeast or AlertType.AtMost or AlertType.DeltaAtLeast
                or AlertType.PercentChange or AlertType.Appears or AlertType.Disappears
                ? Visibility.Visible : Visibility.Collapsed;
            criteriaLabel.Text = selected switch
            {
                AlertType.DeltaAtLeast => "최소 변화량 (양수)",
                AlertType.PercentChange => "최소 변화율 (%)",
                AlertType.AtLeast or AlertType.AtMost => "기준 숫자",
                _ => "기준 문구"
            };
            sensitivityField.Visibility = isArea && selected == AlertType.Change ? Visibility.Visible : Visibility.Collapsed;
            var hasSecondary = !isArea && combinator.SelectedIndex > 0;
            combinator.Visibility = isArea ? Visibility.Collapsed : Visibility.Visible;
            secondaryPanel.Visibility = hasSecondary ? Visibility.Visible : Visibility.Collapsed;
            if (hasSecondary)
            {
                var secMode = secondaryAlerts[Math.Clamp(secondaryRule.SelectedIndex, 0, secondaryAlerts.Length - 1)];
                secondaryTermField.Visibility = secMode is AlertType.AtLeast or AlertType.AtMost or AlertType.DeltaAtLeast
                    or AlertType.PercentChange or AlertType.Appears or AlertType.Disappears
                    ? Visibility.Visible : Visibility.Collapsed;
                secondaryTermLabel.Text = secMode switch
                {
                    AlertType.DeltaAtLeast => "보조 최소 변화량 (양수)",
                    AlertType.PercentChange => "보조 최소 변화율 (%)",
                    AlertType.AtLeast or AlertType.AtMost => "보조 기준 숫자",
                    _ => "보조 기준 문구"
                };
            }
        }
        void SyncCellTargetAlerts()
        {
            var current = SelectedAlert();
            alerts = AlertsFor(HasSelectedCellTarget());
            rule.Items.Clear();
            foreach (var a in alerts)
                rule.Items.Add(AlertLabel(a, isArea));
            var idx = Array.IndexOf(alerts, current);
            rule.SelectedIndex = idx >= 0 ? idx : 0;
            RuleState();
        }
        RuleState();
        rule.SelectionChanged += (_, _) => RuleState();
        combinator.SelectionChanged += (_, _) => RuleState();
        secondaryRule.SelectionChanged += (_, _) => RuleState();
        if (targetRowBox != null && targetColBox != null)
        {
            targetRowBox.SelectionChanged += (_, _) => SyncCellTargetAlerts();
            targetColBox.SelectionChanged += (_, _) => SyncCellTargetAlerts();
        }
        var basicItems = new List<UIElement> { Field("위젯 이름", name), Field("그룹  ·  선택", group).Marg(bottom: 0) };
        var existingGroups = space.Widgets.Select(w => w.Group).Where(g => g.Length > 0).Distinct().OrderBy(g => g).ToArray();
        if (existingGroups.Length > 0)
        {
            var chips = new WrapPanel();
            foreach (var g in existingGroups)
            {
                var targetGroup = g;
                var chip = Btn(g, () => group.Text = targetGroup, "Quiet");
                chip.MinHeight = 26;
                chip.Padding = new Thickness(9, 3, 9, 3);
                chip.FontSize = 11;
                chips.Children.Add(chip.Marg(right: 4, top: 6));
            }
            basicItems.Add(chips);
        }
        var basicSection = Section("기본 정보", basicItems.ToArray());
        var displayItems = new List<UIElement>
        {
            Line(Field("보기", mode).Marg(bottom: 0), right: Field("갱신 주기 (분)", minutes).WidthOf(128).Marg(left: 14, bottom: 0))
        };
        if (isList)
        {
            var row = state.Last?.Reading;
            var headers = draft.Target.Headers;
            var count = Math.Max(headers.Length, row?.Rows.FirstOrDefault()?.Length ?? 0);
            if (count > 1)
            {
                var select = new WrapPanel();
                for (int i = 0; i < count; i++)
                {
                    string header = headers.ElementAtOrDefault(i) ?? "";
                    var item = Toggle(header.Length > 0 ? header : $"{i + 1}열", draft.Columns.Length == 0 || draft.Columns.Contains(i));
                    item.Content = Txt((string)item.Content, 12);
                    item.MaxWidth = 145;
                    item.Checked += (_, _) => Draw();
                    item.Unchecked += (_, _) => Draw();
                    columns.Add((i, item));
                    select.Children.Add(item.Marg(right: 10));
                }
                displayItems.Add(Field("간결한 보기와 변경 확인에 쓸 열", select).Marg(top: 12, bottom: 0));
            }
            if (row is not null)
            {
                var keys = row.Rows.Select(r => Comparison.RowKey(draft, row, r)).Where(k => k != "").Concat(draft.RowKeys).Distinct().Take(100).ToArray();
                if (keys.Length > 1)
                {
                    var selected = new StackPanel();
                    foreach (var key in keys)
                    {
                        var item = Toggle(key, draft.RowKeys.Contains(key));
                        item.Content = Txt(key, 12);
                        item.ToolTip = key;
                        item.Checked += (_, _) => Draw();
                        item.Unchecked += (_, _) => Draw();
                        rowOptions.Add((key, item));
                        selected.Children.Add(item);
                    }
                    var list = Scroll(selected);
                    list.MaxHeight = 126;
                    var selectRows = new Expander { Header = "행 고르기  ·  선택하지 않으면 전체", Content = list, IsExpanded = draft.RowKeys.Length > 0 };
                    selectRows.SetResourceReference(ForegroundProperty, "Soft");
                    displayItems.Add(selectRows.Marg(top: 10));
                }
            }
            displayItems.Add(Field("최대 표시 행 (1~100)", limit).Marg(top: 12, bottom: 0));
        }
        displayItems.Add(Line(Field("카드 스타일", cardStyle).Marg(bottom: 0), right: Field("강조 색상", accentColor).WidthOf(150).Marg(left: 14, bottom: 0)).Marg(top: 12));
        displayItems.Add(top.Marg(top: 10));
        if (!isFeed)
            displayItems.Add(showHeader.Marg(top: 4));
        if (isArea)
            displayItems.Add(lockAspect.Marg(top: 4));
        if (!isFeed && !draft.Url.StartsWith("https://demo.lens.test/", StringComparison.Ordinal))
            displayItems.Add(manual.Marg(top: 6));
        if (feedPointer != null && feedFields != null)
        {
            displayItems.Add(Field("JSON Pointer 경로", feedPointer).Marg(top: 10, bottom: 0));
            displayItems.Add(Field("배열 표시 필드 (선택, 쉼표 구분)", feedFields).Marg(top: 8, bottom: 0));
        }
        if (formulaExpr != null && formulaUnit != null)
        {
            displayItems.Add(Line(Field("수식 (예: round(w('a') * w('b'), 0))", formulaExpr).Marg(right: 10, bottom: 0),
                right: Field("단위", formulaUnit).Marg(bottom: 0)).Marg(top: 10));
        }
        displayItems.Add(scheduleExpander.Marg(top: 8));
        displayItems.Add(exposeToMcp.Marg(top: 8));
        var displaySection = Section("표시와 갱신", displayItems.ToArray()).Marg(top: 12);
        var semanticExpander = new Expander
        {
            Header = "로컬 AI 시맨틱 알림  ·  옵트인",
            IsExpanded = sem.Enabled,
            Content = Col(
                semanticEnabled,
                Field("자연어 조건 (예: 품절이나 무료 배송 변경 시)", semanticPrompt).Marg(top: 8, bottom: 8),
                Row(Txt("최소 신뢰도 (0.50~1.00)", 12, "Soft", true).Marg(right: 8), semanticMinConf),
                semanticSummarize.Marg(top: 8),
                Txt("내용이 실제 변경됐을 때만 루프백 로컬 SLM에 전달합니다. 설정 → 로컬 AI 활성화가 필요합니다.", 11, "Muted", wrap: true).Marg(top: 6)).Marg(top: 6)
        };
        semanticExpander.SetResourceReference(ForegroundProperty, "Soft");
        var alertItems = new List<UIElement>();
        if (cellTargetExpander != null)
            alertItems.Add(cellTargetExpander);
        alertItems.Add(Field("변경 알림", rule));
        alertItems.Add(criteria);
        alertItems.Add(sensitivityField);
        alertItems.Add(advanced);
        if (!isArea)
            alertItems.Add(semanticExpander.Marg(top: 8));
        var externalChannels = space.Options.NotificationChannels.Where(c => c.Enabled && c.Kind != NotificationChannelKind.WindowsToast).ToArray();
        if (externalChannels.Length > 0)
        {
            var chanWrap = new WrapPanel();
            var selectedIds = draft.Rule.ChannelIds ?? [];
            foreach (var ch in externalChannels)
            {
                var cb = Toggle(string.IsNullOrWhiteSpace(ch.Name) ? ch.Kind.ToString() : ch.Name, selectedIds.Contains(ch.Id));
                channelBoxes.Add((ch.Id, cb));
                chanWrap.Children.Add(cb.Marg(right: 10, bottom: 4));
            }
            alertItems.Add(Field("추가 외부 알림 채널 (옵트인)", chanWrap).Marg(top: 10, bottom: 0));
        }
        var alertSection = Section("알림 조건", alertItems.ToArray()).Marg(top: 12);
        var fields = Col(basicSection, displaySection, alertSection);
        manual.IsEnabled = !isFeed && draft.Target.CanRefresh;
        minutes.IsEnabled = isFeed || manual.IsChecked != true;
        manual.Checked += (_, _) => minutes.IsEnabled = false;
        manual.Unchecked += (_, _) => minutes.IsEnabled = true;

        preview = Box(null, "Card", 0, 11);
        preview.Height = 192;
        preview.ClipToBounds = true;
        preview.SizeChanged += (_, _) =>
        {
            if (preview.ActualWidth > 2 && preview.ActualHeight > 2)
                preview.Clip = new RectangleGeometry(new Rect(0, 0, preview.ActualWidth, preview.ActualHeight), 11, 11);
        };
        var previewMode = Btn("카드 크기", () => { }, "Quiet");
        previewMode.MinHeight = 26;
        previewMode.Padding = new Thickness(8, 3, 8, 3);
        previewMode.FontSize = 11;
        previewMode.Click += (_, _) =>
        {
            previewMiniature = !previewMiniature;
            previewMode.Content = previewMiniature ? "바탕화면 크기" : "카드 크기";
            Draw();
        };
        var description = imported ?
            "앱에서 새로 열어 확인합니다. Chrome 로그인은 옮겨오지 않습니다. 앱에서 열리지 않으면 직접 갱신을 선택하세요." :
            isArea ? "그림의 변화를 확인합니다. 숫자는 추정하지 않습니다. 원본에서 확대하거나 위치를 다시 정할 수 있습니다." :
            isList ? "표의 첫 열을 기준으로 새 항목을 확인합니다. 위젯 위에서 설정을 다시 바꿀 수 있습니다." :
            "변경된 내용은 기록에 남습니다. 기준값을 넘었을 때 한 번만 알립니다.";
        if (editing && reset)
            description = "기존 기록은 남기고 선택한 위치에서 새 기준으로 시작합니다.";
        if (!draft.Target.CanRefresh)
            description = "직접 갱신 전용입니다. 비슷한 항목과 구분하기 어려워 자동으로 읽지 않습니다. Chrome에서 직접 보내거나 고유한 제목과 함께 다시 선택하세요.";
        var left = Col(
            Line(Txt("미리보기", 13, "Soft", true), right: Row(previewMode.Marg(right: 6), Badge(TypeName(draft.Target.Kind)))).Marg(bottom: 10),
            preview, Txt(Host(draft.Url), 13, "Ink", true).Marg(top: 14), Txt(description, 12, "Soft", wrap: true).Marg(top: 8));
        if (isList)
            left.Children.Add(Txt("최대 100행 · 30열", 11, "Muted").Marg(top: 5));
        if (imported)
        {
            var source = Txt(draft.Url, 11, "Muted", wrap: true);
            source.MaxHeight = 76;
            left.Children.Add(source.Marg(top: 8));
        }
        var close = Btn("취소", Close);
        close.IsCancel = true;
        save = Btn(editing ? "저장" : "바탕화면에 추가", Save, "Primary", editing ? "\uE74E" : "\uE710");
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                Save();
            }
        };
        save.ToolTip = "Ctrl + Enter";
        error = Txt("", 12, "Bad", wrap: true);
        var bottom = Col(error, Line(new Border(), right: Row(close.Marg(right: 8), save)).Marg(top: 4)).Marg(top: 10);
        var title = Txt(editing ? "위젯 설정" : "내 위젯 만들기", 22, "Ink", true).Marg(bottom: 20);
        var banners = Col();
        if (editing && space.ActiveHealingProposal(draft.Id) is { Candidates.Length: > 0 } proposal)
        {
            var topCandidate = proposal.Candidates[0];
            var previewVal = topCandidate.PreviewReading.Kind == "area" ? "영역 이미지" : topCandidate.PreviewReading.Text;
            var pct = Math.Round(topCandidate.Confidence * 100);
            var reasonText = string.IsNullOrWhiteSpace(topCandidate.Reason) ? "시맨틱 유사도 일치" : topCandidate.Reason;
            var healCard = Box(
                Line(
                    Col(
                        Row(Badge($"치유 제안 ({pct}%)", dot: true).Marg(right: 8), Txt(topCandidate.Source == "local-slm" ? "로컬 AI" : "규칙 분석", 11, "Muted")),
                        Txt($"후보 값: {previewVal}  ·  {reasonText}", 12, "Ink", true, wrap: true).Marg(top: 6),
                        Txt("자동으로 변경하지 않았습니다. 확인 후 승인할 때만 새 앵커를 적용합니다.", 11, "Muted", wrap: true).Marg(top: 3)),
                    right: Row(
                        Btn("무시", () => { space.RejectHealingProposal(draft.Id); DialogResult = false; }, "Quiet").Marg(right: 6),
                        Btn("이 위치로 갱신", () =>
                        {
                            space.AcceptHealingProposal(draft.Id, topCandidate.CandidateIndex);
                            Result = space.Find(draft.Id);
                            DialogResult = true;
                        }, "Primary", "\uE73E"))),
                "Mint", 12, 10, "Focus").Marg(bottom: 14);
            banners.Children.Add(healCard);
        }
        if (!editing && jsonPromotion != null)
        {
            var promoCard = Box(
                Line(
                    Col(
                        Row(Badge("초경량 JSON 전환 가능", dot: true).Marg(right: 8), Txt($"경로 {jsonPromotion.JsonPointer}", 11, "Muted")),
                        Txt("브라우저 프로세스 없이 공개 GET JSON API로 직접 갱신할 수 있습니다 (무인증 · SSRF 검증 완료).", 12, "Ink", wrap: true).Marg(top: 5)),
                    right: Btn("초경량 JSON 피드로 전환", SaveAsJsonPromotion, "Primary", "\uE945")),
                "Mint", 12, 10, "Focus").Marg(bottom: 14);
            banners.Children.Add(promoCard);
        }
        var headerArea = banners.Children.Count > 0 ? Col(title.Marg(bottom: 12), banners) : (UIElement)title;
        var body = Width < 710 ?
            Line(Scroll(Col(left.Marg(bottom: 18), fields).Marg(right: 12)), top: headerArea, bottom: bottom) :
            Line(Scroll(fields.Marg(0, 0, 12)), left: Scroll(left).WidthOf(316).Marg(right: 24), top: headerArea, bottom: bottom);
        Content = body.Marg(24, 22, 16, 22);
        name.TextChanged += (_, _) => Draw();
        mode.SelectionChanged += (_, _) => Draw();
        limit.TextChanged += (_, _) => Draw();
        accentColor.SelectionChanged += (_, _) => Draw();
        showHeader.Checked += (_, _) => Draw();
        showHeader.Unchecked += (_, _) => Draw();
        Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        Draw();
    }

    AlertType SelectedAlert() => alerts[Math.Max(0, rule.SelectedIndex)];
    Widget Draft()
    {
        _ = int.TryParse(minutes.Text, out int interval);
        _ = int.TryParse(limit.Text, out int n);
        _ = int.TryParse(consecutive.Text, out int hits);
        if (!int.TryParse(cooldown.Text, out int hold))
            hold = -1;
        string[] accentKeys = ["", "teal", "blue", "amber", "rose", "violet", "slate"];
        int daysMask = 0;
        for (int d = 0; d < 7; d++)
            if (dayBoxes[d].IsChecked == true)
                daysMask |= 1 << d;
        var hasFrom = TimeOnly.TryParseExact(activeFrom.Text, "HH:mm", out var fromTime);
        var hasUntil = TimeOnly.TryParseExact(activeUntil.Text, "HH:mm", out var untilTime);
        ActiveSchedule? activeHours = activeEnabled.IsChecked == true
            ? new ActiveSchedule
            {
                Enabled = true,
                DaysMask = daysMask,
                From = hasFrom ? fromTime : new TimeOnly(9, 0),
                Until = hasUntil ? untilTime : new TimeOnly(18, 0)
            }
            : null;
        var picks = columns.Where(p => p.box.IsChecked == true).Select(p => p.index).ToArray();
        var pickedRow = targetRowBox is { SelectedIndex: > 0 } ? targetRowKeys[targetRowBox.SelectedIndex] : "";
        var pickedCol = targetColBox is { SelectedIndex: > 0 } ? targetColNames[targetColBox.SelectedIndex] : "";
        var comb = (original.Target.Kind == "area" || SelectedAlert() == AlertType.None) ? AlertCombinator.None : (AlertCombinator)Math.Clamp(combinator.SelectedIndex, 0, 2);
        AlertClause? secClause = comb == AlertCombinator.None
            ? null
            : new AlertClause(secondaryAlerts[Math.Clamp(secondaryRule.SelectedIndex, 0, secondaryAlerts.Length - 1)], secondaryTerm.Text.Trim());
        var priority = silentAlert.IsChecked == true ? AlertPriority.Silent : AlertPriority.Normal;
        double.TryParse(semanticMinConf.Text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var minConf);
        var semanticCfg = semanticEnabled.IsChecked == true
            ? new SemanticAlertConfig
            {
                Enabled = true,
                Prompt = semanticPrompt.Text.Trim(),
                MinConfidence = minConf,
                SummarizeChanges = semanticSummarize.IsChecked == true
            }
            : null;
        var selectedChannels = channelBoxes.Where(x => x.Box.IsChecked == true).Select(x => x.Id).ToArray();
        return original with
        {
            Name = name.Text.Trim(),
            Group = group.Text.Trim(),
            Interval = interval,
            Limit = n,
            ExposeToMcp = exposeToMcp.IsChecked == true,
            Columns = picks.Length == columns.Count ? [] : picks,
            Compact = original.Source != SourceKind.Web || mode.SelectedIndex == 1,
            Feed = feedPointer != null
                ? new FeedSource { Pointer = feedPointer.Text.Trim(), Fields = feedFields?.Text.Trim() ?? "" }
                : original.Feed,
            Formula = formulaExpr != null && original.Formula != null
                ? original.Formula with { Expression = formulaExpr.Text.Trim(), Unit = formulaUnit?.Text.Trim() ?? "" }
                : original.Formula,
            RowKeys = rowOptions.Count == 0 ? original.RowKeys : rowOptions.Where(p => p.box.IsChecked == true).Select(p => p.key).ToArray(),
            Layout = original.Layout with
            {
                Top = top.IsChecked == true
            },
            ActiveHours = activeHours,
            Style = new WidgetStyle
            {
                Card = (CardStyle)Math.Clamp(cardStyle.SelectedIndex, 0, 2),
                ShowHeader = showHeader.IsChecked == true,
                Accent = accentKeys[Math.Clamp(accentColor.SelectedIndex, 0, accentKeys.Length - 1)],
                LockAspect = lockAspect.IsChecked == true
            },
            ManualOnly = original.Source == SourceKind.Web && (!original.Target.CanRefresh || manual.IsChecked == true),
            Rule = SelectedAlert() == AlertType.None && semanticCfg == null ? new() : new(
                SelectedAlert(),
                term.Text.Trim(),
                hits,
                hold,
                sensitivity.SelectedIndex switch { 1 => VisualSensitivity.High, 2 => VisualSensitivity.Low, _ => VisualSensitivity.Normal },
                pickedRow,
                pickedCol,
                comb,
                secClause,
                priority,
                semanticCfg,
                selectedChannels.Length > 0 ? selectedChannels : null)
        };
    }
    void Draw()
    {
        if (preview == null)
            return;
        var w = Draft();
        var fullImage = previewMiniature ? null : (snapshot?.Image ?? space.WidgetImage(original.Id));
        preview.Child = WidgetBody.Build(w with
        {
            Limit = Math.Clamp(w.Limit, 1, 100)
        }, state, previewMiniature, fullImage);
    }
    void Save()
    {
        try
        {
            if (activeEnabled.IsChecked == true && (!TimeOnly.TryParseExact(activeFrom.Text, "HH:mm", out _) || !TimeOnly.TryParseExact(activeUntil.Text, "HH:mm", out _)))
                throw new InvalidDataException("활성 시간대를 24시간 형식(예: 09:00)으로 입력하세요.");
            var w = Draft();
            if (w.ActiveHours?.Enabled == true && w.ActiveHours.DaysMask == 0)
                throw new InvalidDataException("활성 요일을 하루 이상 선택하세요.");
            if (w.Rule.Consecutive is < 1 or > 10 || w.Rule.CooldownMinutes is < 0 or > 1440)
                throw new InvalidDataException("연속 확인은 1~10회, 재알림 제한은 0~1,440분으로 설정하세요.");
            if ((w.Rule.TargetRowKey.Length > 0) != (w.Rule.TargetColumn.Length > 0))
                throw new InvalidDataException("특정 셀 감시는 행과 열을 모두 선택해야 합니다.");
            if (w.Rule.Semantic != null && !w.Rule.Semantic.Valid())
                throw new InvalidDataException("시맨틱 알림 조건은 240자 이하, 최소 신뢰도는 0.50~1.00 사이로 입력하세요.");
            if (w.Source == SourceKind.Formula && w.Formula != null && !Formula.TryValidate(w.Formula.Expression, out _, out var formulaErr))
                throw new InvalidDataException(formulaErr);
            w.Check();
            if (columns.Count > 0 && columns.All(p => p.box.IsChecked != true))
                throw new InvalidDataException("표시할 열을 하나 이상 고르세요.");
            if (state.Last is { } sample && !Comparison.Compatible(w, sample.Reading))
                throw new InvalidDataException("표의 열 제목과 첫 열의 값이 비어 있거나 중복됩니다. 고유한 제목과 행이 있는 표를 골라 주세요.");
            var isNumericRule = SelectedAlert() is AlertType.AtLeast or AlertType.AtMost or AlertType.Increase or AlertType.Decrease
                or AlertType.DeltaAtLeast or AlertType.PercentChange;
            if (isNumericRule && state.Last != null)
            {
                if (w.Rule.HasCellTarget && Comparison.TargetCellNumber(w, state.Last.Reading) == null)
                    throw new InvalidDataException("선택한 행·열 셀에 숫자가 표시되는지 확인해 주세요.");
                if (!w.Rule.HasCellTarget && Comparison.Number(state.Last.Reading.Text) == null)
                    throw new InvalidDataException("숫자 하나가 표시되는 부분을 선택해 주세요.");
            }
            space.AddOrEdit(w, snapshot, reset);
            Result = w;
            DialogResult = true;
        }
        catch (InvalidDataException ex) { error.Text = ex.Message; }
        catch (Exception) { error.Text = "저장할 수 없습니다. 디스크와 접근 권한을 확인하세요."; }
    }

    void SaveAsJsonPromotion()
    {
        if (jsonPromotion == null)
            return;
        try
        {
            _ = int.TryParse(minutes.Text, out int interval);
            if (interval is < 1 or > 1440)
                interval = 5;
            var widgetName = string.IsNullOrWhiteSpace(name.Text) ? Host(jsonPromotion.EndpointUrl) : name.Text.Trim();
            var anchor = FeedParser.MakeAnchor(SourceKind.Json, jsonPromotion.MatchedReading);
            var w = new Widget
            {
                Name = widgetName[..Math.Min(180, widgetName.Length)],
                Group = group.Text.Trim(),
                Url = jsonPromotion.EndpointUrl,
                Source = SourceKind.Json,
                Feed = new FeedSource { Pointer = jsonPromotion.JsonPointer, Fields = jsonPromotion.Fields },
                Target = anchor,
                Interval = interval,
                Compact = true,
                Limit = Math.Clamp(original.Limit, 1, 100),
                Layout = original.Layout with
                {
                    Width = jsonPromotion.MatchedReading.Kind == "list" ? 380 : 300,
                    Height = jsonPromotion.MatchedReading.Kind == "list" ? 230 : 145
                }
            };
            w.Check();
            var snap = new Snapshot(jsonPromotion.MatchedReading, [], [], [], DateTimeOffset.UtcNow);
            space.AddOrEdit(w, snap, reset: true);
            Result = w;
            DialogResult = true;
        }
        catch (InvalidDataException ex) { error.Text = ex.Message; }
        catch (Exception) { error.Text = "JSON 피드 위젯으로 저장할 수 없습니다."; }
    }

    public static Guid? Preview(Window owner, Workspace space, string url, Anchor target, Snapshot sample, Widget? edit = null, bool imported = false, bool update = false,
        JsonPromotionCandidate? jsonPromotion = null)
    {
        var draft = edit ?? new Widget { Name = sample.Reading.Caption, Url = url, Target = target, Compact = false };
        bool changedKind = draft.Target.Kind != target.Kind;
        var title = string.IsNullOrWhiteSpace(draft.Name) ? Host(url) : draft.Name;
        var clip = sample.Reading.Clip;
        var layout = draft.Layout;
        if (edit == null)
        {
            var width = (int)Math.Clamp(clip.Width + 8, 270, 520);
            var height = (int)Math.Clamp(clip.Height * (width - 8) / clip.Width + 8, 126, 430);
            layout = layout with
            {
                Width = width,
                Height = height
            };
        }
        var columns = changedKind ? [] : draft.Columns;
        if (!changedKind && target.Kind == "list" && draft.Target.Headers.Length > 0)
        {
            var matching = columns.Select(i => draft.Target.Headers.ElementAtOrDefault(i))
                .Select(name => Array.IndexOf(target.Headers, name)).Where(i => i >= 0).ToArray();
            if (matching.Length != columns.Length && !Ask(owner, "새로운 표에 없는 열이 있습니다. 표시할 열을 다시 고를까요?"))
                return null;
            columns = matching;
        }
        draft = draft with
        {
            Name = title[..Math.Min(180, title.Length)],
            Url = url,
            Target = target,
            ManualOnly = !target.CanRefresh || update || (draft.Target.CanRefresh && draft.ManualOnly),
            Columns = columns,
            RowKeys = changedKind ? [] : draft.RowKeys,
            Rule = changedKind ? new Alert() : draft.Rule,
            Layout = layout,
            Compact = !changedKind && draft.Compact
        };
        var editor = new EditorWindow(space, draft, sample, !update, imported, jsonPromotion) { Owner = owner };
        return editor.ShowDialog() == true ? editor.Result?.Id : null;
    }
}
