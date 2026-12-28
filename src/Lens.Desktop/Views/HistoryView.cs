using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class HistoryView
{
    public Guid? WidgetId { get; set; }
    public int Days { get; set; }
    public bool AlertsOnly { get; set; }
    public int Limit { get; set; } = 20;

    public void Reset(Guid? id = null)
    {
        WidgetId = id;
        Days = 0;
        AlertsOnly = false;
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
        void Filter()
        {
            WidgetId = target.SelectedIndex > 0 ? items[target.SelectedIndex - 1].Id : null;
            Days = days[Math.Max(0, period.SelectedIndex)];
            AlertsOnly = alerts.IsChecked == true;
            Limit = 20;
            redraw();
        }
        target.SelectionChanged += (_, _) => Filter();
        period.SelectionChanged += (_, _) => Filter();
        alerts.Click += (_, _) => Filter();

        var filters = new WrapPanel();
        filters.Children.Add(target.Marg(right: 8, bottom: 6));
        filters.Children.Add(period.Marg(right: 12, bottom: 6));
        filters.Children.Add(alerts.Marg(top: 3));

        var from = Days == 0 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddDays(-Days);
        var history = space.Store.History(WidgetId)
            .Where(h => h.Time >= from && (!AlertsOnly || h.Alert) && space.Find(h.WidgetId) != null)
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
            FrameworkElement Side(string label, string text, byte[]? bytes)
            {
                FrameworkElement contents;
                if (bytes == null)
                {
                    var scroll = Scroll(Txt(text.Length == 0 ? "(비어 있음)" : text, 14, "Ink", wrap: true));
                    scroll.MaxHeight = 178;
                    contents = scroll;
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
            comparer.Children.Add(Side("이전", entry.Before, entry.BeforePreview).Marg(right: 5));
            comparer.Children.Add(Side("변경 후", entry.After, entry.AfterPreview).Marg(left: 5));
            var view = Btn("원본 위치 열기", () => shell.OpenSource(widget.Id), "Quiet", "\uE8A7");
            view.HorizontalAlignment = HorizontalAlignment.Right;
            var info = Col(head);
            if (entry.Summary.Length > 0)
                info.Children.Add(Txt(entry.Summary, 13, "Accent", true, true).Marg(top: 7));
            if (entry.AlertedAt != null && entry.AlertedAt != entry.Time)
                info.Children.Add(Txt("연속 확인 알림   " + Workspace.Time(entry.AlertedAt), 12, "Soft").Marg(top: 6));
            rows.Children.Add(Box(Col(info, comparer.Marg(top: 12, bottom: 4), view), "Card", 16, 12).Marg(0, 0, 10, 12));
        }

        if (history.Length > Limit)
            rows.Children.Add(Btn("기록 더 보기", () => { Limit += 20; redraw(); }, "Quiet").Marg(bottom: 8));

        var actions = Row(Btn("필터 초기화", () => { Reset(null); redraw(); }, "Quiet"));
        if (history.Length > 0)
            actions.Children.Add(Btn("모든 기록 지우기", () =>
            {
                if (!Ask(owner, "사용 중인 모든 위젯의 변경 기록을 삭제할까요? 위젯과 최근 값은 유지됩니다.", danger: true, confirmLabel: "기록 삭제"))
                    return;
                space.Store.ClearHistory(space.Widgets.Select(w => w.Id));
                redraw();
            }, "Quiet"));

        var title = WidgetId is { } id ? space.Find(id)?.Name + " · 변경 기록" : "변경 기록";
        return Line(Scroll(rows), top: Col(
            Line(Txt(title, 24, "Ink", true), right: actions).Marg(bottom: 14),
            filters,
            Txt($"최근 {(WidgetId.HasValue ? 50 : 100)}건에서 {history.Length}건 표시", 12, "Muted").Marg(top: 4, bottom: 12)));
    }
}
