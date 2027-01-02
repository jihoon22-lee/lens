using System.Globalization;

namespace Lens.Core;

public sealed record FormulaEvalResult(decimal? Value, string Error, ErrorKind Kind);

public sealed record FormulaBindingValue(decimal? Value, decimal Delta, bool Available);

/// Pure AST recursive-descent formula evaluator. Zero scripting engines, zero dynamic code execution.
public static class Formula
{
    public const int MaxLength = 512;
    public const int MaxDepth = 16;
    public const int MaxBindings = 16;

    enum TokKind { Number, Ident, String, Plus, Minus, Star, Slash, LParen, RParen, Comma, Gt, Lt, Ge, Le, Eq, Ne, Eof }

    readonly record struct Token(TokKind Kind, string Text);

    abstract record Expr;
    sealed record LitExpr(decimal Value) : Expr;
    sealed record UnaryNegExpr(Expr Operand) : Expr;
    sealed record BinaryExpr(TokKind Op, Expr Left, Expr Right) : Expr;
    sealed record RefExpr(string Alias, bool IsDelta) : Expr;
    sealed record CallExpr(string Name, Expr[] Args) : Expr;

    public static FormulaEvalResult Evaluate(
        string expression,
        IReadOnlyDictionary<string, FormulaBindingValue> bindings)
    {
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > MaxLength)
            return new(null, "수식은 1~512자여야 합니다.", ErrorKind.SchemaChanged);
        if (bindings.Count > MaxBindings)
            return new(null, "참조 위젯은 최대 16개까지 가능합니다.", ErrorKind.SchemaChanged);
        try
        {
            var tokens = Tokenize(expression);
            var parser = new Parser(tokens);
            var ast = parser.Parse();
            var value = Eval(ast, bindings);
            return new(value, "", ErrorKind.None);
        }
        catch (FormulaDependencyException ex)
        {
            return new(null, ex.Message, ErrorKind.TargetMissing);
        }
        catch (DivideByZeroException)
        {
            return new(null, "0으로 나눌 수 없습니다.", ErrorKind.SchemaChanged);
        }
        catch (OverflowException)
        {
            return new(null, "계산 결과가 허용 범위를 초과했습니다.", ErrorKind.SchemaChanged);
        }
        catch (InvalidDataException ex)
        {
            return new(null, ex.Message, ErrorKind.SchemaChanged);
        }
    }

    public static bool TryValidate(string expression, out string[] aliases, out string error)
    {
        aliases = [];
        error = "";
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > MaxLength)
        {
            error = "수식은 1~512자여야 합니다.";
            return false;
        }
        try
        {
            var tokens = Tokenize(expression);
            var ast = new Parser(tokens).Parse();
            var found = new HashSet<string>(StringComparer.Ordinal);
            CollectAliases(ast, found);
            if (found.Count > MaxBindings)
            {
                error = "참조 위젯은 최대 16개까지 가능합니다.";
                return false;
            }
            aliases = found.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            return true;
        }
        catch (InvalidDataException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static bool CheckCycles(IEnumerable<Widget> allWidgets, Widget candidate, out string error)
    {
        error = "";
        var map = allWidgets.ToDictionary(w => w.Id);
        map[candidate.Id] = candidate;

        var inDegree = new Dictionary<Guid, int>();
        var dependents = new Dictionary<Guid, List<Guid>>();
        foreach (var id in map.Keys)
        {
            inDegree[id] = 0;
            dependents[id] = [];
        }

        foreach (var w in map.Values)
        {
            if (w.Source != SourceKind.Formula || w.Formula == null)
                continue;
            foreach (var src in w.Formula.Bindings.Values.Distinct())
            {
                if (src == w.Id)
                {
                    error = "수식 위젯이 자기 자신을 참조할 수 없습니다.";
                    return false;
                }
                if (!map.ContainsKey(src))
                    continue;
                dependents[src].Add(w.Id);
                inDegree[w.Id]++;
            }
        }

        var queue = new Queue<Guid>(inDegree.Where(p => p.Value == 0).Select(p => p.Key));
        int visited = 0;
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            visited++;
            foreach (var next in dependents[cur])
            {
                inDegree[next]--;
                if (inDegree[next] == 0)
                    queue.Enqueue(next);
            }
        }

        if (visited != map.Count)
        {
            error = "수식 위젯 간 순환 참조가 감지되었습니다.";
            return false;
        }
        return true;
    }

    public static Widget[] TopologicalDependents(IEnumerable<Widget> allWidgets, IReadOnlyCollection<Guid> changedIds)
    {
        if (changedIds.Count == 0)
            return [];
        var map = allWidgets.ToDictionary(w => w.Id);
        var dependents = new Dictionary<Guid, List<Guid>>();
        foreach (var w in map.Values)
        {
            if (w.Source != SourceKind.Formula || w.Formula == null)
                continue;
            foreach (var src in w.Formula.Bindings.Values.Distinct())
            {
                if (!dependents.TryGetValue(src, out var list))
                    dependents[src] = list = [];
                list.Add(w.Id);
            }
        }

        var affected = new HashSet<Guid>();
        var bfs = new Queue<Guid>(changedIds);
        while (bfs.Count > 0)
        {
            var cur = bfs.Dequeue();
            if (!dependents.TryGetValue(cur, out var nexts))
                continue;
            foreach (var n in nexts)
                if (affected.Add(n))
                    bfs.Enqueue(n);
        }
        if (affected.Count == 0)
            return [];

        var inDegree = affected.ToDictionary(id => id, _ => 0);
        foreach (var id in affected)
        {
            if (map[id].Formula == null)
                continue;
            foreach (var src in map[id].Formula!.Bindings.Values.Distinct())
                if (affected.Contains(src))
                    inDegree[id]++;
        }

        var ready = new Queue<Guid>(inDegree.Where(p => p.Value == 0).Select(p => p.Key));
        var ordered = new List<Widget>(affected.Count);
        while (ready.Count > 0)
        {
            var cur = ready.Dequeue();
            ordered.Add(map[cur]);
            if (!dependents.TryGetValue(cur, out var nexts))
                continue;
            foreach (var n in nexts)
            {
                if (!affected.Contains(n))
                    continue;
                inDegree[n]--;
                if (inDegree[n] == 0)
                    ready.Enqueue(n);
            }
        }
        return ordered.ToArray();
    }

    static void CollectAliases(Expr expr, HashSet<string> aliases)
    {
        switch (expr)
        {
            case RefExpr r:
                aliases.Add(r.Alias);
                break;
            case UnaryNegExpr u:
                CollectAliases(u.Operand, aliases);
                break;
            case BinaryExpr b:
                CollectAliases(b.Left, aliases);
                CollectAliases(b.Right, aliases);
                break;
            case CallExpr c:
                foreach (var a in c.Args)
                    CollectAliases(a, aliases);
                break;
        }
    }

    static decimal Eval(Expr expr, IReadOnlyDictionary<string, FormulaBindingValue> bindings) => expr switch
    {
        LitExpr l => l.Value,
        UnaryNegExpr u => -Eval(u.Operand, bindings),
        RefExpr r => ResolveRef(r, bindings),
        BinaryExpr b => EvalBinary(b.Op, Eval(b.Left, bindings), Eval(b.Right, bindings)),
        CallExpr c => EvalCall(c.Name, c.Args, bindings),
        _ => throw new InvalidDataException("지원하지 않는 수식 요소입니다.")
    };

    static decimal ResolveRef(RefExpr r, IReadOnlyDictionary<string, FormulaBindingValue> bindings)
    {
        if (!bindings.TryGetValue(r.Alias, out var b) || !b.Available || b.Value is not decimal v)
            throw new FormulaDependencyException($"참조 위젯 확인 필요 ({r.Alias})");
        return r.IsDelta ? b.Delta : v;
    }

    static decimal EvalBinary(TokKind op, decimal a, decimal b) => op switch
    {
        TokKind.Plus => checked(a + b),
        TokKind.Minus => checked(a - b),
        TokKind.Star => checked(a * b),
        TokKind.Slash => b == 0 ? throw new DivideByZeroException() : a / b,
        TokKind.Gt => a > b ? 1m : 0m,
        TokKind.Lt => a < b ? 1m : 0m,
        TokKind.Ge => a >= b ? 1m : 0m,
        TokKind.Le => a <= b ? 1m : 0m,
        TokKind.Eq => a == b ? 1m : 0m,
        TokKind.Ne => a != b ? 1m : 0m,
        _ => throw new InvalidDataException("지원하지 않는 연산자입니다.")
    };

    static decimal EvalCall(string name, Expr[] args, IReadOnlyDictionary<string, FormulaBindingValue> bindings)
    {
        var vals = args.Select(a => Eval(a, bindings)).ToArray();
        return name switch
        {
            "min" => vals.Length >= 1 ? vals.Min() : throw new InvalidDataException("min()에는 인자가 1개 이상 필요합니다."),
            "max" => vals.Length >= 1 ? vals.Max() : throw new InvalidDataException("max()에는 인자가 1개 이상 필요합니다."),
            "sum" => vals.Length >= 1 ? vals.Aggregate(0m, (acc, v) => checked(acc + v)) : throw new InvalidDataException("sum()에는 인자가 1개 이상 필요합니다."),
            "avg" => vals.Length >= 1 ? vals.Aggregate(0m, (acc, v) => checked(acc + v)) / vals.Length : throw new InvalidDataException("avg()에는 인자가 1개 이상 필요합니다."),
            "abs" => vals.Length == 1 ? Math.Abs(vals[0]) : throw new InvalidDataException("abs()에는 인자 1개가 필요합니다."),
            "round" => vals.Length switch
            {
                1 => Math.Round(vals[0], 0, MidpointRounding.AwayFromZero),
                2 => Math.Round(vals[0], Math.Clamp((int)vals[1], 0, 12), MidpointRounding.AwayFromZero),
                _ => throw new InvalidDataException("round(x[, digits]) 형식을 사용하세요.")
            },
            "clamp" => vals.Length == 3
                ? (vals[1] > vals[2] ? throw new InvalidDataException("clamp(x, min, max) 범위를 확인하세요.") : Math.Clamp(vals[0], vals[1], vals[2]))
                : throw new InvalidDataException("clamp(x, min, max)에는 인자 3개가 필요합니다."),
            _ => throw new InvalidDataException($"지원하지 않는 함수입니다: {name}")
        };
    }

    static List<Token> Tokenize(string src)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < src.Length)
        {
            var c = src[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < src.Length && char.IsAsciiDigit(src[i + 1])))
            {
                int start = i;
                bool dot = false;
                while (i < src.Length && (char.IsAsciiDigit(src[i]) || (!dot && src[i] == '.')))
                {
                    if (src[i] == '.')
                        dot = true;
                    i++;
                }
                list.Add(new(TokKind.Number, src[start..i]));
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                int start = i;
                while (i < src.Length && (char.IsAsciiLetterOrDigit(src[i]) || src[i] == '_'))
                    i++;
                list.Add(new(TokKind.Ident, src[start..i]));
                continue;
            }
            if (c is '"' or '\'')
            {
                var quote = c;
                i++;
                int start = i;
                while (i < src.Length && src[i] != quote)
                    i++;
                if (i >= src.Length)
                    throw new InvalidDataException("닫히지 않은 문자열이 있습니다.");
                var text = src[start..i];
                if (text.Length is 0 or > 32 || !text.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_'))
                    throw new InvalidDataException($"유효하지 않은 위젯 별칭입니다: {text}");
                i++;
                list.Add(new(TokKind.String, text));
                continue;
            }
            if (i + 1 < src.Length)
            {
                var two = src.Substring(i, 2);
                TokKind? tk = two switch
                {
                    ">=" => TokKind.Ge,
                    "<=" => TokKind.Le,
                    "==" => TokKind.Eq,
                    "!=" => TokKind.Ne,
                    _ => null
                };
                if (tk.HasValue)
                {
                    list.Add(new(tk.Value, two));
                    i += 2;
                    continue;
                }
            }
            TokKind single = c switch
            {
                '+' => TokKind.Plus,
                '-' => TokKind.Minus,
                '*' => TokKind.Star,
                '/' => TokKind.Slash,
                '(' => TokKind.LParen,
                ')' => TokKind.RParen,
                ',' => TokKind.Comma,
                '>' => TokKind.Gt,
                '<' => TokKind.Lt,
                _ => throw new InvalidDataException($"허용되지 않는 문자입니다: {c}")
            };
            list.Add(new(single, c.ToString()));
            i++;
        }
        list.Add(new(TokKind.Eof, ""));
        return list;
    }

    sealed class FormulaDependencyException(string message) : Exception(message);

    sealed class Parser(List<Token> tokens)
    {
        int pos;
        int depth;
        Token Peek => tokens[pos];
        Token Next() => tokens[pos++];

        public Expr Parse()
        {
            var expr = ParseCompare();
            if (Peek.Kind != TokKind.Eof)
                throw new InvalidDataException($"예상하지 못한 토큰입니다: {Peek.Text}");
            return expr;
        }

        Expr Enter(Func<Expr> inner)
        {
            if (++depth > MaxDepth)
                throw new InvalidDataException("수식 중첩 깊이가 최대치(16)를 초과했습니다.");
            try
            { return inner(); }
            finally { depth--; }
        }

        Expr ParseCompare()
        {
            var left = ParseAdd();
            while (Peek.Kind is TokKind.Gt or TokKind.Lt or TokKind.Ge or TokKind.Le or TokKind.Eq or TokKind.Ne)
            {
                var op = Next().Kind;
                left = new BinaryExpr(op, left, ParseAdd());
            }
            return left;
        }

        Expr ParseAdd()
        {
            var left = ParseMul();
            while (Peek.Kind is TokKind.Plus or TokKind.Minus)
            {
                var op = Next().Kind;
                left = new BinaryExpr(op, left, ParseMul());
            }
            return left;
        }

        Expr ParseMul()
        {
            var left = ParseUnary();
            while (Peek.Kind is TokKind.Star or TokKind.Slash)
            {
                var op = Next().Kind;
                left = new BinaryExpr(op, left, ParseUnary());
            }
            return left;
        }

        Expr ParseUnary()
        {
            if (Peek.Kind == TokKind.Minus)
            {
                Next();
                return Enter(() => new UnaryNegExpr(ParseUnary()));
            }
            if (Peek.Kind == TokKind.Plus)
            {
                Next();
                return Enter(ParseUnary);
            }
            return ParsePrimary();
        }

        Expr ParsePrimary()
        {
            var tok = Peek;
            if (tok.Kind == TokKind.Number)
            {
                Next();
                if (!decimal.TryParse(tok.Text, NumberStyles.Number, CultureInfo.InvariantCulture, out var num))
                    throw new InvalidDataException($"숫자를 해석할 수 없습니다: {tok.Text}");
                return new LitExpr(num);
            }
            if (tok.Kind == TokKind.LParen)
            {
                Next();
                var inner = Enter(ParseCompare);
                if (Next().Kind != TokKind.RParen)
                    throw new InvalidDataException("닫는 괄호 ')'가 필요합니다.");
                return inner;
            }
            if (tok.Kind == TokKind.Ident)
            {
                var name = Next().Text.ToLowerInvariant();
                if (Next().Kind != TokKind.LParen)
                    throw new InvalidDataException($"함수 또는 참조 호출은 '('가 필요합니다: {name}");
                if (name is "w" or "delta")
                {
                    var arg = Next();
                    if (arg.Kind != TokKind.String)
                        throw new InvalidDataException($"{name}() 안에는 따옴표로 묶은 별칭을 입력하세요. 예: {name}(\"usd\")");
                    if (Next().Kind != TokKind.RParen)
                        throw new InvalidDataException($"{name}()의 닫는 괄호가 필요합니다.");
                    return new RefExpr(arg.Text, name == "delta");
                }
                if (name is not ("min" or "max" or "avg" or "sum" or "abs" or "round" or "clamp"))
                    throw new InvalidDataException($"지원하지 않는 함수입니다: {name}");
                var args = new List<Expr>();
                if (Peek.Kind != TokKind.RParen)
                {
                    args.Add(Enter(ParseCompare));
                    while (Peek.Kind == TokKind.Comma)
                    {
                        Next();
                        args.Add(Enter(ParseCompare));
                        if (args.Count > 16)
                            throw new InvalidDataException("함수 인자가 너무 많습니다.");
                    }
                }
                if (Next().Kind != TokKind.RParen)
                    throw new InvalidDataException($"함수 {name}()의 닫는 괄호가 필요합니다.");
                return new CallExpr(name, args.ToArray());
            }
            throw new InvalidDataException($"예상하지 못한 토큰입니다: {tok.Text}");
        }
    }
}
