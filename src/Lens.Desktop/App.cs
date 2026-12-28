using System.Runtime.InteropServices;
using System.Security.Principal;
using Lens.Desktop.Views;
using System.Windows.Threading;

namespace Lens.Desktop;

internal sealed class App : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        string identity = @"Local\" + LocalProtection.AppId + "." + WindowsIdentity.GetCurrent().User!.Value;
        using var guard = new Mutex(true, identity, out bool first);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, identity + ".activate");
        using var inbox = new EventWaitHandle(false, EventResetMode.AutoReset, identity + ".inbox");
        bool importing = args.Contains("--inbox");
        if (!first)
        {
            (importing ? inbox : activate).Set();
            return 0;
        }
        using var installing = new Mutex(false, @"Local\" + LocalProtection.AppId + ".App.Running");
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\" + LocalProtection.AppId + ".App.Quit");
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            Ui.Initialize();
            using var shell = OpenShell(LocalProtection.DataPath);
            EventHandler<UnobservedTaskExceptionEventArgs> unobserved = (_, e) =>
            {
                e.SetObserved();
                shell.Space.Diagnostics.Record("task", e.Exception.InnerException?.GetType().Name ?? e.Exception.GetType().Name);
            };
            TaskScheduler.UnobservedTaskException += unobserved;
            var wake = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => app.Dispatcher.BeginInvoke(shell.Manage), null, -1, false);
            var pickup = ThreadPool.RegisterWaitForSingleObject(inbox, (_, _) => app.Dispatcher.BeginInvoke(shell.ProcessInbox), null, -1, false);
            var stop = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => app.Dispatcher.BeginInvoke(shell.Quit), null, -1, false);
            app.Startup += (_, _) => shell.Launch(args.Contains("--tray") || importing);
            app.SessionEnding += (_, _) => shell.Dispose();
            app.DispatcherUnhandledException += (_, e) =>
            {
                if (e.Exception is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidDataException)
                {
                    e.Handled = true;
                    shell.Space.Diagnostics.Record("ui", e.Exception.GetType().Name);
                    Ui.Warn(null, "변경을 저장하지 못했습니다. 디스크 여유 공간과 파일 권한을 확인하세요.");
                }
                else if (e.Exception is COMException)
                {
                    e.Handled = true;
                    shell.Space.Diagnostics.Record("ui", "COMException");
                }
            };
            try
            {
                int result = app.Run();
                return result;
            }
            finally
            {
                TaskScheduler.UnobservedTaskException -= unobserved;
                wake.Unregister(null);
                pickup.Unregister(null);
                stop.Unregister(null);
            }
        }
        catch (Exception err)
        {
            var message = err is System.Security.Cryptography.CryptographicException ?
                "현재 Windows 계정에서 저장된 자료를 열 수 없습니다. 기존 자료는 유지됩니다." :
                "앱을 시작하지 못했습니다. 설치 상태와 사용자 폴더 접근 권한을 확인하세요.";
            Ui.Warn(null, message + " (" + err.GetType().Name + ")");
            return 1;
        }
        finally { guard.ReleaseMutex(); }
    }

    static Shell OpenShell(string folder)
    {
        try
        {
            return new Shell(folder);
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidDataException)
        {
            var latest = new RecoveryFiles(folder).Latest();
            if (latest == null)
                throw;
            var answer = MessageBox.Show(
                "저장소 파일을 열 수 없습니다. 최근 자동 백업에서 설정과 위젯을 복구할까요?\n기존 파일은 별도 사본으로 보존됩니다.",
                "lens", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.Yes);
            if (answer != MessageBoxResult.Yes)
                throw;
            var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var db = Path.Combine(folder, "board.sqlite" + suffix);
                if (File.Exists(db))
                    File.Move(db, Path.Combine(folder, $"board.sqlite.corrupt-{stamp}{suffix}"));
            }
            var shell = new Shell(folder);
            var backup = shell.Space.Store.PreviewBackup(File.ReadAllBytes(latest));
            shell.Space.Restore(backup);
            shell.Space.Diagnostics.Record("recovery", "db_recovered");
            return shell;
        }
    }
}
