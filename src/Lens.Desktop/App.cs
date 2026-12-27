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
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            Ui.Initialize();
            using var shell = new Shell(LocalProtection.DataPath);
            var wake = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => app.Dispatcher.BeginInvoke(shell.Manage), null, -1, false);
            var pickup = ThreadPool.RegisterWaitForSingleObject(inbox, (_, _) => app.Dispatcher.BeginInvoke(shell.ProcessInbox), null, -1, false);
            app.Startup += (_, _) => shell.Launch(args.Contains("--tray") || importing);
            app.SessionEnding += (_, _) => shell.Dispose();
            app.DispatcherUnhandledException += (_, e) =>
            {
                if (e.Exception is IOException or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidDataException)
                {
                    e.Handled = true;
                    Ui.Warn(null, "변경을 저장하지 못했습니다. 디스크 여유 공간과 파일 권한을 확인하세요.");
                }
            };
            int result = app.Run();
            wake.Unregister(null);
            pickup.Unregister(null);
            return result;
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
}
