namespace Lens.Desktop;

internal sealed record DiagnosticEvent(DateTimeOffset Time, string Category, string Code);

// Privacy-safe local event ring buffer. Never record URLs, widget names,
// web content, profile paths or raw exception messages.
internal sealed class DiagnosticLog
{
    const int Capacity = 100;
    readonly object gate = new();
    readonly Queue<DiagnosticEvent> entries = new(Capacity);

    public void Record(string category, string code)
    {
        if (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(code))
            return;
        lock (gate)
        {
            if (entries.Count >= Capacity)
                entries.Dequeue();
            entries.Enqueue(new DiagnosticEvent(DateTimeOffset.UtcNow, category, code));
        }
    }

    public DiagnosticEvent[] Snapshot()
    {
        lock (gate)
            return entries.Reverse().ToArray();
    }

    public int Count
    {
        get
        {
            lock (gate)
                return entries.Count;
        }
    }
}
