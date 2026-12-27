using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal sealed class ImportChoice : Window
{
    public Widget? Update { get; private set; }
    public ImportChoice(IReadOnlyList<Widget> matches, ImportClip clip, Snapshot sample)
    {
        Frame(this, "Chrome에서 받은 조각 · lens", 446, 426);
        ResizeMode = ResizeMode.NoResize;
        var choice = Choice("저장할 위치", new[] { "새 위젯 만들기" }.Concat(matches.Select(w => w.Name + " 갱신")).ToArray(), 0);
        var preview = Box(Png(sample.Preview), "Card", 12);
        preview.Height = 164;
        var cancel = Btn("취소", Close);
        cancel.IsCancel = true;
        var next = Btn("계속", () =>
        {
            Update = choice.SelectedIndex > 0 ? matches[choice.SelectedIndex - 1] : null;
            DialogResult = true;
        }, "Primary");
        Content = Col(Txt("Chrome에서 보낸 조각", 20, "Ink", true),
            Txt(Host(clip.Url), 13, "Muted").Marg(top: 4, bottom: 14), preview,
            choice.Marg(top: 14), Line(new Border(), right: Row(cancel.Marg(right: 8), next)).Marg(top: 16)).Marg(22, 20, 22, 20);
    }
}
