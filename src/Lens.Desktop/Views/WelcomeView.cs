using System.Windows.Input;
using static Lens.Desktop.Views.Ui;

namespace Lens.Desktop.Views;

internal static class WelcomeView
{
    public static FrameworkElement Build(Window owner, Shell shell)
    {
        var intro = Txt("자주 보는 부분만 골라\n바탕화면에 놓으세요", 30, "Ink", true);
        intro.LineHeight = 43;
        intro.TextAlignment = TextAlignment.Center;
        var desc = Txt("주소 입력  →  영역 선택  →  미리보기에서 바탕화면에 추가", 14, "Soft", wrap: true);
        desc.TextAlignment = TextAlignment.Center;

        var url = new TextBox { FontSize = 14, MinHeight = 44, Padding = new Thickness(14, 8, 14, 8) };
        url.SetResourceReference(FrameworkElement.StyleProperty, "PlainTextBox");
        url.Named("웹 주소");
        var prompt = Txt("웹 주소를 붙여넣으세요 (예: news.ycombinator.com)", 14, "Muted").Marg(14);
        prompt.IsHitTestVisible = false;
        url.TextChanged += (_, _) => prompt.Visibility = url.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        void Go()
        {
            if (url.Text.Length == 0)
            {
                shell.Browse("");
                return;
            }
            if (!TryUrl(url.Text, out var target))
            {
                Warn(owner, "웹 주소를 확인하세요.");
                return;
            }
            shell.Browse(target);
        }
        url.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Go(); } };

        var form = Box(Line(Layers(url, prompt), right: Btn("웹 열기", Go, "Primary", "\uE8A7").Marg(0, 2, 2, 2)), "Card", 6, 14);
        form.MaxWidth = 540;
        var example = Btn("예제 페이지에서 만들어 보기", () => shell.Browse(Wire.Demo), "Quiet", "\uE7C3");
        example.HorizontalAlignment = HorizontalAlignment.Center;
        example.ToolTip = "로그인 없이 숫자, 표, 그래프를 선택해 볼 수 있습니다.";

        var steps = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, MaxWidth = 540 };
        void Step(string num, string title, string detail)
        {
            var tile = Box(Col(
                Row(Badge(num), Txt(title, 12, "Ink", true).Marg(left: 7)),
                Txt(detail, 11, "Muted", wrap: true).Marg(top: 6)), "SurfaceSubtle", 12, 10, null).Marg(4, 0, 4, 0);
            steps.Children.Add(tile);
        }
        Step("1", "웹 열기", "내장 브라우저 또는 Chrome 확장");
        Step("2", "영역 선택", "클릭해 숫자·표, 드래그해 그래프");
        Step("3", "바탕화면 배치", "원본 탭을 닫아도 자동 갱신");

        var main = Col(Illustration(), intro.Marg(top: 16), desc.Marg(top: 12),
            form.Marg(top: 24), example.Marg(top: 12), steps.Marg(top: 20));
        main.VerticalAlignment = VerticalAlignment.Center;
        main.MaxWidth = 560;
        var foot = Txt("주소와 선택한 조각은 이 PC에 암호화해 저장됩니다.", 12, "Muted");
        foot.TextAlignment = TextAlignment.Center;
        return Line(Scroll(main), bottom: foot.Marg(top: 18));
    }

    static FrameworkElement Illustration()
    {
        var c = new Canvas { Width = 398, Height = 182, HorizontalAlignment = HorizontalAlignment.Center };
        void Put(UIElement e, double x, double y)
        {
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
            c.Children.Add(e);
        }
        var backdrop = Box(null, "Mint", 0, 78, null);
        backdrop.Width = 348;
        backdrop.Height = 146;
        Put(backdrop, 27, 16);
        var list = Col(Txt("스터디룸 예약", 12, "Ink", true).Marg(bottom: 10));
        foreach (var name in new[] { "소나무", "자작나무", "단풍나무" })
            list.Children.Add(Line(Txt(name, 11, "Soft"), right: Txt(name == "자작나무" ? "가능" : "마감", 11, name == "자작나무" ? "Accent" : "Muted", true)).Marg(bottom: 7));
        Put(Box(list, "Card", 13, 12).WidthOf(166), 211, 10);
        var trend = new System.Windows.Shapes.Path
        {
            Stroke = B("Accent"),
            StrokeThickness = 2.5,
            StrokeLineJoin = PenLineJoin.Round,
            Data = Geometry.Parse("M0 36 L18 29 32 31 52 16 72 28 88 27 116 10 131 15 152 4"),
            Fill = Brushes.Transparent
        };
        Put(Box(Col(Txt("오늘의 남은 좌석", 12, "Soft", true), Line(Txt("12석", 25, "Ink", true), right: Badge("+3")).Marg(top: 4),
            trend.Marg(top: 9)), "Card", 13, 12).WidthOf(190), 18, 37);
        var icon = Box(new Image { Source = Ui.Icon(), Width = 38, Height = 38 }, "Card", 4, 13, "Stroke");
        Put(icon, 252, 123);
        return c;
    }
}
