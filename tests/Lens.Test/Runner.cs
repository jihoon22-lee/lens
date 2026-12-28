using System.Xml.Linq;
using Lens.Core;

namespace Lens.Test;

internal sealed class Suite
{
    public readonly XElement Cases = new("testsuite", new XAttribute("name", "Lens.Core"));
    public int Failures { get; private set; }

    public void Run(string name, Action test)
    {
        var row = new XElement("testcase", new XAttribute("name", name));
        try
        {
            test();
        }
        catch (Exception ex)
        {
            Failures++;
            Console.Error.WriteLine(name + ": " + ex);
            row.Add(new XElement("failure", ex.ToString()));
        }
        Cases.Add(row);
    }

    public static void Check(bool condition, string message = "Expected true")
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    public static void Equal<T>(T expected, T actual, string? label = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{label ?? "Value"} mismatch: expected <{expected}>, got <{actual}>");
    }

    public static void Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected exception {typeof(TException).Name}");
    }
}

internal static class Fixtures
{
    public static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    public static readonly Widget DefaultWidget = new()
    {
        Name = "예매",
        Url = "https://example.test/tickets",
        Target = new Anchor { Tag = "span", Attrs = new() { ["id"] = "seats" } }
    };
    public static readonly Snapshot First = Value("₩1,250");
    public static readonly Observation Start = new() { Last = First, Attempted = Now };

    public static Snapshot Value(string text, string kind = "value", string[][]? rows = null, byte p = 1) =>
        new(new Reading { Text = text, Kind = kind, Rows = rows ?? [], Clip = new(0, 0, 130, 55) }, [p], [p, p, p], [p], Now);

    public static Assessment Observe(AlertType type, string term, string before, string after, Options? settings = null) =>
        Comparison.Observe(DefaultWidget with { Rule = new(type, term) }, new Observation { Last = Value(before) }, Value(after), settings ?? new());
}

internal sealed class TestProtection : IProtection
{
    public int RemainingWrites { get; set; } = int.MaxValue;
    public byte[] Seal(byte[] b) => RemainingWrites-- > 0 ? b : throw new System.Security.Cryptography.CryptographicException();
    public byte[] Open(byte[] b) => b;
}
