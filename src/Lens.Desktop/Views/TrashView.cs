using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class TrashView
{
    public static FrameworkElement Build(Window owner, Workspace space, Action<Guid> restore, Action redraw)
    {
        var panel = Col(Txt("복원하면 위젯과 기록, 배치가 돌아옵니다. 영구 삭제한 항목은 복원할 수 없습니다.", 13, "Soft", wrap: true).Marg(bottom: 16));
        foreach (var w in space.Trash)
        {
            var actions = Row(
                Btn("복원", () => restore(w.Id), "Quiet", "\uE777").Marg(right: 6),
                Btn("영구 삭제", () =>
                {
                    if (!Ask(owner, $"‘{w.Name}’ 위젯과 기록을 영구 삭제할까요? 되돌릴 수 없습니다.", danger: true, confirmLabel: "영구 삭제"))
                        return;
                    space.Purge(w.Id);
                    redraw();
                }, "Danger", "\uE74D"));
            panel.Children.Add(Box(Line(Col(Txt(w.Name, 15, "Ink", true),
                Txt(Host(w.Url) + "  ·  " + Workspace.Time(w.RemovedAt) + " 삭제", 12, "Muted").Marg(top: 3)),
                right: actions), "Card", 15, 12).Marg(bottom: 10));
        }
        return Line(Scroll(panel), top: Txt("휴지통", 25, "Ink", true).Marg(bottom: 20));
    }
}
