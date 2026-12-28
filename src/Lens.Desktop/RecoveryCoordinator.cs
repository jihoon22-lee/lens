namespace Lens.Desktop;

/// Coalesces rapid layout/config edits into a single debounced recovery backup write,
/// while supporting synchronous pre-mutation backups and clean flush on shutdown.
internal sealed class RecoveryCoordinator(
    Func<Options, Widget[], byte[]> export,
    Action<byte[]> save,
    DiagnosticLog diagnostics,
    int debounceMs = 2000) : IDisposable
{
    readonly object gate = new();
    readonly SemaphoreSlim writeLock = new(1, 1);
    CancellationTokenSource? debounceCts;
    (Options Options, Widget[] Widgets)? pending;
    Task active = Task.CompletedTask;
    bool disposed;

    public string Warning { get; private set; } = "";
    public int ScheduledWrites { get; private set; }

    public void SaveNow(Options options, Widget[] widgets, bool nonFatal = false)
    {
        lock (gate)
        {
            pending = null;
            debounceCts?.Cancel();
        }
        writeLock.Wait();
        try
        {
            save(export(options, widgets));
            Warning = "";
        }
        catch (Exception ex) when (nonFatal && IsRecoverable(ex))
        {
            diagnostics.Record("recovery", ex.GetType().Name);
            Warning = "복구용 자동 백업을 저장하지 못했습니다. 디스크 공간과 권한을 확인하세요.";
        }
        finally { writeLock.Release(); }
    }

    public void Schedule(Options options, Widget[] widgets)
    {
        lock (gate)
        {
            if (disposed)
                return;
            pending = (options, widgets);
            debounceCts?.Cancel();
            debounceCts?.Dispose();
            var cts = debounceCts = new CancellationTokenSource();
            active = Task.Run(() => DrainAfterDelay(cts.Token));
        }
    }

    async Task DrainAfterDelay(CancellationToken token)
    {
        try
        {
            if (debounceMs > 0)
                await Task.Delay(debounceMs, token);
        }
        catch (OperationCanceledException) { return; }
        await FlushPendingAsync();
    }

    async Task FlushPendingAsync()
    {
        (Options Options, Widget[] Widgets)? snapshot;
        lock (gate)
        {
            snapshot = pending;
            pending = null;
        }
        if (snapshot is not { } work)
            return;
        await writeLock.WaitAsync();
        try
        {
            save(export(work.Options, work.Widgets));
            ScheduledWrites++;
            Warning = "";
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            diagnostics.Record("recovery", ex.GetType().Name);
            Warning = "복구용 자동 백업을 저장하지 못했습니다. 디스크 공간과 권한을 확인하세요.";
        }
        finally { writeLock.Release(); }
    }

    static bool IsRecoverable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidDataException;

    public void Dispose()
    {
        (Options Options, Widget[] Widgets)? remaining;
        Task running;
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            remaining = pending;
            pending = null;
            debounceCts?.Cancel();
            debounceCts?.Dispose();
            debounceCts = null;
            running = active;
        }
        try
        { running.Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception) { }
        if (remaining is { } work && writeLock.Wait(TimeSpan.FromSeconds(2)))
        {
            try
            {
                save(export(work.Options, work.Widgets));
                ScheduledWrites++;
                Warning = "";
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                diagnostics.Record("recovery", ex.GetType().Name);
                Warning = "복구용 자동 백업을 저장하지 못했습니다. 디스크 공간과 권한을 확인하세요.";
            }
            finally { writeLock.Release(); }
        }
        writeLock.Dispose();
    }
}
