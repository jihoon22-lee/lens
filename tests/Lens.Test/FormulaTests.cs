using Lens.Core;
using static Lens.Test.Fixtures;
using static Lens.Test.Suite;

namespace Lens.Test;

internal static class FormulaTests
{
    public static void Register(Suite suite)
    {
        suite.Run("Formula evaluates arithmetic, comparisons, delta and pure functions", () =>
        {
            var bindings = new Dictionary<string, FormulaBindingValue>
            {
                ["usd"] = new(1350m, 10m, true),
                ["qty"] = new(3.5m, -0.5m, true),
                ["fee"] = new(250m, 0m, true)
            };
            Equal(4975m, Formula.Evaluate("round(w('usd') * w('qty') + w('fee'), 0)", bindings).Value);
            Equal(10m, Formula.Evaluate("delta(\"usd\")", bindings).Value);
            Equal(1m, Formula.Evaluate("w('usd') > 1300", bindings).Value);
            Equal(0m, Formula.Evaluate("w('usd') < 1000", bindings).Value);
            Equal(250m, Formula.Evaluate("min(w('usd'), w('fee'))", bindings).Value);
            Equal(1350m, Formula.Evaluate("max(w('usd'), w('fee'))", bindings).Value);
            Equal(10m, Formula.Evaluate("clamp(50, 0, 10)", bindings).Value);
            Equal(5m, Formula.Evaluate("abs(-5)", bindings).Value);
            Equal(1600m, Formula.Evaluate("sum(w('usd'), w('fee'))", bindings).Value);
            Equal(800m, Formula.Evaluate("avg(w('usd'), w('fee'))", bindings).Value);
        });

        suite.Run("Formula handles divide-by-zero, missing dependencies, depth and length caps safely", () =>
        {
            var bindings = new Dictionary<string, FormulaBindingValue>
            {
                ["a"] = new(10m, 0m, true),
                ["b"] = new(0m, 0m, true),
                ["bad"] = new(null, 0m, false)
            };
            var divZero = Formula.Evaluate("w('a') / w('b')", bindings);
            Check(divZero.Value == null && divZero.Kind == ErrorKind.SchemaChanged);

            var missing = Formula.Evaluate("w('bad') + 1", bindings);
            Check(missing.Value == null && missing.Kind == ErrorKind.TargetMissing);

            var unknownFn = Formula.Evaluate("eval('1+1')", bindings);
            Check(unknownFn.Value == null && unknownFn.Kind == ErrorKind.SchemaChanged);

            var tooDeep = new string('(', 20) + "1" + new string(')', 20);
            Check(!Formula.TryValidate(tooDeep, out _, out _));

            var tooLong = new string('1', Formula.MaxLength + 1);
            Check(!Formula.TryValidate(tooLong, out _, out _));
        });

        suite.Run("Formula CheckCycles rejects self-loops and multi-hop cycles and orders dependents topologically", () =>
        {
            var baseA = DefaultWidget with { Id = Guid.NewGuid(), Name = "A" };
            var fB = DefaultWidget with
            {
                Id = Guid.NewGuid(),
                Name = "B",
                Url = Wire.FormulaUrl,
                Source = SourceKind.Formula,
                Formula = new FormulaSource { Expression = "w('a') * 2", Bindings = new() { ["a"] = baseA.Id } }
            };
            var fC = DefaultWidget with
            {
                Id = Guid.NewGuid(),
                Name = "C",
                Url = Wire.FormulaUrl,
                Source = SourceKind.Formula,
                Formula = new FormulaSource { Expression = "w('b') + 1", Bindings = new() { ["b"] = fB.Id } }
            };
            fB.Check();
            fC.Check();
            Check(Formula.CheckCycles([baseA, fB], fC, out _));

            // Topological order when A changes must evaluate B before C.
            var ordered = Formula.TopologicalDependents([baseA, fC, fB], [baseA.Id]);
            Equal(2, ordered.Length);
            Equal(fB.Id, ordered[0].Id);
            Equal(fC.Id, ordered[1].Id);

            // Self-loop rejected.
            var selfLoop = fB with { Formula = new FormulaSource { Expression = "w('self')", Bindings = new() { ["self"] = fB.Id } } };
            Check(!Formula.CheckCycles([baseA], selfLoop, out _));

            // Two-hop cycle B -> C -> B rejected.
            var cycleB = fB with { Formula = new FormulaSource { Expression = "w('c') + 1", Bindings = new() { ["c"] = fC.Id } } };
            Check(!Formula.CheckCycles([baseA, fB, fC], cycleB, out _));
        });
    }
}
