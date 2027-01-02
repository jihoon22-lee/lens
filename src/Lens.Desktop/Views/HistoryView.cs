using System.Text;
using Microsoft.Win32;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class HistoryView
{
    public Guid? WidgetId { get; set; }
    public int Days { get; set; }
    public bool AlertsOnly { get; set; }
    public string Keyword { get; set; } = "";
    public int Limit { get; set; } = 20;

    public void Reset(Guid? id = null)
    {
        WidgetId = id;
        Days = 0;
        AlertsOnly = false;
        Keyword = "";
        Limit = 20;
    }

    public FrameworkElement Build(Window owner, Shell shell, Action redraw)
    {
        var space = shell.Space;
        var rows = new StackPanel();
        var items = space.Widgets.OrderBy(w => w.Name).ToArray();
        var target = Choice("기록 위젯", new[] { "모든 위젯" }.Concat(items.Select(w => w.Name)).ToArray(),
            Array.FindIndex(items, w => w.Id == WidgetId) + 1).WidthOf(195);
        int[] days = [0, 1, 7, 30];
        var period = Choice("기록 기간", ["전체 기간", "최근 24시간", "최근 7일", "최근 30일"], Array.IndexOf(days, Days)).WidthOf(135);
        var alerts = Toggle("알림만", AlertsOnly).Named("알림만");
        var search = new TextBox { Text = Keyword, ToolTip = "기록 내용·위젯 이름 검색" }.WidthOf(175).Named("기록 검색");
        var searchHint = Txt("기록 검색", 12, "Muted").Marg(left: 10);
        searchHint.IsHitTestVisible = false;
        searchHint.Visibility = Keyword.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        void Filter()
        {
            WidgetId = target.SelectedIndex > 0 ? items[target.SelectedIndex - 1].Id : null;
            Days = days[Math.Max(0, period.SelectedIndex)];
            AlertsOnly = alerts.IsChecked == true;
            Keyword = search.Text;
            Limit = 20;
            redraw();
        }
        target.SelectionChanged += (_, _) => Filter();
        period.SelectionChanged += (_, _) => Filter();
        alerts.Click += (_, _) => Filter();
        search.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Filter(); } };
        search.TextChanged += (_, _) => searchHint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        var filters = new WrapPanel();
        filters.Children.Add(target.Marg(right: 8, bottom: 6));
        filters.Children.Add(period.Marg(right: 8, bottom: 6));
        filters.Children.Add(Layers(search, searchHint).Marg(right: 12, bottom: 6));
        filters.Children.Add(alerts.Marg(top: 3));

        var from = Days == 0 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddDays(-Days);
        var term = Keyword.Trim();
        var history = space.Store.History(WidgetId)
            .Where(h => h.Time >= from && (!AlertsOnly || h.Alert) && space.Find(h.WidgetId) is { } w &&
                (term.Length == 0 || (w.Name + "\n" + h.Before + "\n" + h.After + "\n" + h.Summary)
                    .Contains(term, StringComparison.CurrentCultureIgnoreCase)))
            .ToArray();

        if (history.Length == 0)
            rows.Children.Add(Box(Col(Txt("아직 기록된 변경이 없습니다.", 16, "Ink", true),
                Txt("처음 읽은 값이 기준이 됩니다. 이후에 내용이 달라지면 여기에 기록됩니다.", 13, "Muted", wrap: true).Marg(top: 8)), pad: 22));

        foreach (var entry in history.Take(Limit))
        {
            var widget = space.Find(entry.WidgetId);
            if (widget == null)
                continue;
            var stamp = Txt(entry.Time.LocalDateTime.ToString("yyyy.MM.dd  HH:mm:ss"), 12, "Muted");
            var head = Line(Txt(widget.Name, 15, "Ink", true), left: entry.Alert ? Badge("알림", dot: true).Marg(right: 10) : null, right: stamp);
            var beforeLines = entry.Before.Split('\n');
            var afterLines = entry.After.Split('\n');
            var beforeSet = beforeLines.ToHashSet();
            var afterSet = afterLines.ToHashSet();
            FrameworkElement Side(string label, string text, byte[]? bytes, bool isAfter)
            {
                FrameworkElement contents;
                if (bytes == null)
                {
                    if (text.Length == 0)
                        contents = Txt("(비어 있음)", 14, "Muted");
                    else
                    {
                        var linesPanel = Col();
                        var lines = isAfter ? afterLines : beforeLines;
                        var peer = isAfter ? beforeSet : afterSet;
                        foreach (var lineText in lines)
                        {
                            var diff = !peer.Contains(lineText);
                            var rowText = Txt(lineText, 13, diff ? (isAfter ? "Success" : "Bad") : "Ink", diff, wrap: true);
                            if (diff)
                            {
                                var pill = Box(rowText, isAfter ? "SuccessFill" : "DangerSoft", 0, 5, null);
                                pill.Padding = new Thickness(6, 3, 6, 3);
                                linesPanel.Children.Add(pill.Marg(bottom: 3));
                            }
                            else
                                linesPanel.Children.Add(rowText.Marg(bottom: 2));
                        }
                        var scroll = Scroll(linesPanel);
                        scroll.MaxHeight = 178;
                        contents = scroll;
                    }
                }
                else
                {
                    var img = Png(bytes);
                    img.MaxHeight = 150;
                    contents = Box(img, "ImageMatte", 4, 6, "Line");
                }
                return Box(Col(Txt(label, 11, "Muted", true).Marg(bottom: 7), contents), "SurfaceSubtle", 12, 9, null);
            }
            var comparer = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            comparer.Children.Add(Side("이전", entry.Before, entry.BeforePreview, false).Marg(right: 5));
            comparer.Children.Add(Side("변경 후", entry.After, entry.AfterPreview, true).Marg(left: 5));
            var view = Btn("원본 위치 열기", () => shell.OpenSource(widget.Id), "Quiet", "\uE8A7");
            var cardActions = Row();
            if (entry.BeforePreview != null && entry.AfterPreview != null)
            {
                var iciFound = Platform.IciLauncher.FindExecutable(space.Options.IciExecutablePath) != null;
                var iciBtn = Btn("ici로 정밀 비교", () =>
                {
                    if (!Platform.IciLauncher.LaunchCompare(entry.BeforePreview, entry.AfterPreview, space.Options.IciExecutablePath, out var err))
                        Warn(owner, err);
                }, "Quiet", "\uE8B8", iciFound ? "ici로 픽셀 diff·자동 정렬 비교" : "ici.exe를 찾을 수 없습니다. 설정에서 경로를 지정하세요.");
                iciBtn.IsEnabled = iciFound;
                cardActions.Children.Add(iciBtn.Marg(right: 6));
            }
            cardActions.Children.Add(view);
            cardActions.HorizontalAlignment = HorizontalAlignment.Right;
            var info = Col(head);
            if (entry.Summary.Length > 0)
                info.Children.Add(Txt(entry.Summary, 13, "Accent", true, true).Marg(top: 7));
            if (entry.AlertedAt != null && entry.AlertedAt != entry.Time)
                info.Children.Add(Txt("연속 확인 알림   " + Workspace.Time(entry.AlertedAt), 12, "Soft").Marg(top: 6));
            rows.Children.Add(Box(Col(info, comparer.Marg(top: 12, bottom: 4), cardActions), "Card", 16, 12).Marg(0, 0, 10, 12));
        }

        if (history.Length > Limit)
            rows.Children.Add(Btn("기록 더 보기", () => { Limit += 20; redraw(); }, "Quiet").Marg(bottom: 8));

        var actions = Row(Btn("필터 초기화", () => { Reset(null); redraw(); }, "Quiet"));
        if (WidgetId is { } selectedId && space.Find(selectedId) is { } selectedWidget &&
            (selectedWidget.Target.Kind == "value" || selectedWidget.Rule.HasCellTarget))
            actions.Children.Add(Btn("추이 분석", () => shell.Trend(selectedId), "Quiet", "\uE9D2"));
        if (history.Length > 0)
        {
            actions.Children.Add(Btn("내보내기", () => ExportHistory(owner, space, history), "Quiet", "\uEDE1"));
            var scoped = WidgetId.HasValue;
            var clearLabel = scoped ? "이 위젯 기록 지우기" : "모든 기록 지우기";
            var clearPrompt = scoped
                ? $"‘{space.Find(WidgetId!.Value)?.Name}’ 위젯의 변경 기록만 삭제할까요? 위젯과 최근 값은 유지됩니다."
                : "사용 중인 모든 위젯의 변경 기록을 삭제할까요? 위젯과 최근 값은 유지됩니다.";
            actions.Children.Add(Btn(clearLabel, () =>
            {
                if (!Ask(owner, clearPrompt, danger: true, confirmLabel: "기록 삭제"))
                    return;
                space.Store.ClearHistory(scoped ? [WidgetId!.Value] : space.Widgets.Select(w => w.Id));
                redraw();
            }, "Quiet"));
        }

        var title = WidgetId is { } id ? space.Find(id)?.Name + " · 변경 기록" : "변경 기록";
        return Line(Scroll(rows), top: Col(
            Line(Txt(title, 24, "Ink", true), right: actions).Marg(bottom: 14),
            filters,
            Txt($"최근 {(WidgetId.HasValue ? 50 : 100)}건에서 {history.Length}건 표시", 12, "Muted").Marg(top: 4, bottom: 12)));
    }

    static void ExportHistory(Window owner, Workspace space, History[] entries)
    {
        var dlg = new SaveFileDialog
        {
            Filter = "CSV 파일|*.csv|JSON 파일|*.json",
            FileName = "lens-history-" + DateTime.Now.ToString("yyyyMMdd") + ".csv"
        };
        if (dlg.ShowDialog(owner) != true)
            return;
        try
        {
            if (Path.GetExtension(dlg.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                var payload = entries.Select(h => new
                {
                    widget = space.Find(h.WidgetId)?.Name ?? "",
                    time = h.Time.ToLocalTime().ToString("O"),
                    alert = h.Alert,
                    summary = h.Summary,
                    before = h.Before,
                    after = h.After
                });
                File.WriteAllText(dlg.FileName, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            }
            else
            {
                static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
                var sb = new StringBuilder();
                sb.AppendLine("시각,위젯,알림,요약,이전,변경 후");
                foreach (var h in entries)
                {
                    var name = space.Find(h.WidgetId)?.Name ?? "";
                    sb.AppendLine(string.Join(',',
                        Csv(h.Time.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")),
                        Csv(name),
                        h.Alert ? "Y" : "N",
                        Csv(h.Summary),
                        Csv(h.Before),
                        Csv(h.After)));
                }
                File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
            }
            Info(owner, "변경 기록을 내보냈습니다.");
        }
        catch (Exception) { Warn(owner, "변경 기록을 저장할 수 없습니다."); }
    }
}
