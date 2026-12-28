using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace Lens.Desktop.Platform;

internal enum ToastVerb
{
    History,
    Source,
    MuteHour
}

internal sealed record ToastAction(ToastVerb Verb, Guid WidgetId);

// Zero-dependency WinRT COM ABI notifier for unpackaged Windows 11 apps.
// Falls back cleanly to tray balloon tips whenever WinRT toast activation is unavailable.
internal sealed class ToastNotifier : IDisposable
{
    public const string AppUserModelId = "JihoonLee." + LocalProtection.AppId;
    const string AumidRegistryPath = @"Software\Classes\AppUserModelId\" + AppUserModelId;
    const int MaxTrackedToasts = 20;

    static readonly Guid IidToastManagerStatics = new("50AC103F-D235-4598-BBEF-98FE4D1A3AD4");
    static readonly Guid IidToastNotificationFactory = new("04124B20-82C6-4229-B109-FD9ED4662B53");
    static readonly Guid IidXmlDocumentIO = new("6CD0E74E-EE65-4489-9EBF-CA43E87BA637");
    static readonly Guid IidToastActivatedEventArgs = new("E3BF92F3-C197-436F-8265-0625824F8DAC");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string sourceString, uint length, out nint hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsDeleteString(nint hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern nint WindowsGetStringRawBuffer(nint hstring, out uint length);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int RoGetActivationFactory(nint activatableClassId, ref Guid iid, out nint factory);

    [ComImport, Guid("50AC103F-D235-4598-BBEF-98FE4D1A3AD4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastNotificationManagerStatics
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int CreateToastNotifier(out nint notifier);
        [PreserveSig] int CreateToastNotifierWithId(nint applicationId, out nint notifier);
        [PreserveSig] int GetTemplateContent(int type, out nint xmlDoc);
    }

    [ComImport, Guid("6CD0E74E-EE65-4489-9EBF-CA43E87BA637"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IXmlDocumentIO
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int LoadXml(nint xml);
    }

    [ComImport, Guid("04124B20-82C6-4229-B109-FD9ED4662B53"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastNotificationFactory
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int CreateToastNotification(nint xmlDoc, out nint notification);
    }

    [ComImport, Guid("AB54DE2D-97D9-5528-B6AD-105AFE156530"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastActivatedHandler
    {
        [PreserveSig] int Invoke(nint sender, nint args);
    }

    [ComImport, Guid("61C2402F-0ED0-5A18-AB69-59F4AA99A368"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastDismissedHandler
    {
        [PreserveSig] int Invoke(nint sender, nint args);
    }

    [ComImport, Guid("997E2675-059E-4E60-8B06-1760917C8B80"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastNotification
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int GetContent(out nint content);
        [PreserveSig] int PutExpirationTime(nint value);
        [PreserveSig] int GetExpirationTime(out nint value);
        [PreserveSig] int AddDismissed(IToastDismissedHandler handler, out long token);
        [PreserveSig] int RemoveDismissed(long token);
        [PreserveSig] int AddActivated(IToastActivatedHandler handler, out long token);
    }

    [ComImport, Guid("75927B93-03F3-41EC-91D3-6E5BAC1B38E7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastNotifier
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int Show(nint notification);
    }

    [ComImport, Guid("E3BF92F3-C197-436F-8265-0625824F8DAC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IToastActivatedEventArgs
    {
        [PreserveSig] int GetIids(out uint iidCount, out nint iids);
        [PreserveSig] int GetRuntimeClassName(out nint className);
        [PreserveSig] int GetTrustLevel(out int trustLevel);
        [PreserveSig] int GetArguments(out nint arguments);
    }

    sealed class ActivatedHandler(Action<string> callback) : IToastActivatedHandler
    {
        public int Invoke(nint sender, nint args)
        {
            if (args == 0)
                return 0;
            nint typed = 0;
            nint hstr = 0;
            try
            {
                var iid = IidToastActivatedEventArgs;
                if (Marshal.QueryInterface(args, in iid, out typed) != 0 || typed == 0)
                    return 0;
                var eventArgs = (IToastActivatedEventArgs)Marshal.GetObjectForIUnknown(typed);
                if (eventArgs.GetArguments(out hstr) == 0 && hstr != 0)
                {
                    var raw = WindowsGetStringRawBuffer(hstr, out _);
                    var value = Marshal.PtrToStringUni(raw);
                    if (!string.IsNullOrEmpty(value))
                        callback(value);
                }
            }
            catch (Exception) { }
            finally
            {
                if (hstr != 0)
                    _ = WindowsDeleteString(hstr);
                if (typed != 0)
                    Marshal.Release(typed);
            }
            return 0;
        }
    }

    sealed class DismissedHandler(Action onDismissed) : IToastDismissedHandler
    {
        public int Invoke(nint sender, nint args)
        {
            try
            { onDismissed(); }
            catch (Exception) { }
            return 0;
        }
    }

    readonly Action<ToastAction> onAction;
    readonly object liveLock = new();
    readonly List<(nint ToastPtr, ActivatedHandler Activated, DismissedHandler Dismissed)> live = [];
    bool registered;
    bool disposed;

    public ToastNotifier(Action<ToastAction> onAction)
    {
        this.onAction = onAction;
    }

    public bool EnsureRegistered()
    {
        if (registered)
            return true;
        try
        {
            _ = SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
            using var key = Registry.CurrentUser.CreateSubKey(AumidRegistryPath);
            key.SetValue("DisplayName", "lens");
            var icon = Path.Combine(AppContext.BaseDirectory, "extension", "icon128.png");
            if (File.Exists(icon))
                key.SetValue("IconUri", icon);
            registered = true;
            return true;
        }
        catch (Exception) { return false; }
    }

    public static string BuildXml(Widget widget, string summary)
    {
        var id = widget.Id.ToString("N");
        var title = Escape(widget.Name[..Math.Min(80, widget.Name.Length)]);
        var body = widget.Target.Kind == "area" ? "관심 영역이 달라졌습니다."
            : string.IsNullOrWhiteSpace(summary) ? "표시 내용이 바뀌었습니다."
            : summary[..Math.Min(180, summary.Length)];
        var escapedBody = Escape(body);
        var host = Escape(Views.Ui.Host(widget.Url));
        var audio = widget.Rule.Priority == AlertPriority.Silent ? "\n              <audio silent=\"true\"/>" : "";
        return $"""
            <toast launch="history:{id}">{audio}
              <visual>
                <binding template="ToastGeneric">
                  <text>{title}</text>
                  <text>{escapedBody}</text>
                  <text placement="attribution">{host}</text>
                </binding>
              </visual>
              <actions>
                <action content="변경 기록" arguments="history:{id}" activationType="foreground"/>
                <action content="원본 열기" arguments="source:{id}" activationType="foreground"/>
                <action content="1시간 무음" arguments="mute:{id}" activationType="foreground"/>
              </actions>
            </toast>
            """;
    }

    public static ToastAction? ParseAction(string? argument)
    {
        if (string.IsNullOrWhiteSpace(argument))
            return null;
        var sep = argument.IndexOf(':');
        if (sep <= 0 || sep >= argument.Length - 1)
            return null;
        if (!Guid.TryParseExact(argument[(sep + 1)..], "N", out var id))
            return null;
        return argument[..sep] switch
        {
            "history" => new ToastAction(ToastVerb.History, id),
            "source" => new ToastAction(ToastVerb.Source, id),
            "mute" => new ToastAction(ToastVerb.MuteHour, id),
            _ => null
        };
    }

    public bool Show(Widget widget, string summary)
    {
        if (disposed || !EnsureRegistered())
            return false;
        nint managerPtr = 0, notifierPtr = 0, docPtr = 0, docIoPtr = 0, factoryPtr = 0, toastPtr = 0;
        nint hManager = 0, hFactory = 0, hAppId = 0, hXml = 0;
        try
        {
            hManager = CreateHString("Windows.UI.Notifications.ToastNotificationManager");
            var iidMgr = IidToastManagerStatics;
            if (RoGetActivationFactory(hManager, ref iidMgr, out managerPtr) != 0 || managerPtr == 0)
                return false;
            var manager = (IToastNotificationManagerStatics)Marshal.GetObjectForIUnknown(managerPtr);

            if (manager.GetTemplateContent(0, out docPtr) != 0 || docPtr == 0)
                return false;
            var iidIo = IidXmlDocumentIO;
            if (Marshal.QueryInterface(docPtr, in iidIo, out docIoPtr) != 0 || docIoPtr == 0)
                return false;
            var xmlIo = (IXmlDocumentIO)Marshal.GetObjectForIUnknown(docIoPtr);
            hXml = CreateHString(BuildXml(widget, summary));
            if (xmlIo.LoadXml(hXml) != 0)
                return false;

            hFactory = CreateHString("Windows.UI.Notifications.ToastNotification");
            var iidFac = IidToastNotificationFactory;
            if (RoGetActivationFactory(hFactory, ref iidFac, out factoryPtr) != 0 || factoryPtr == 0)
                return false;
            var factory = (IToastNotificationFactory)Marshal.GetObjectForIUnknown(factoryPtr);
            if (factory.CreateToastNotification(docPtr, out toastPtr) != 0 || toastPtr == 0)
                return false;

            var handler = new ActivatedHandler(arg =>
            {
                if (ParseAction(arg) is { } action)
                    onAction(action);
            });
            var trackedPtr = toastPtr;
            var dismissed = new DismissedHandler(() => ReleaseTracked(trackedPtr));
            var toast = (IToastNotification)Marshal.GetObjectForIUnknown(toastPtr);
            if (toast.AddActivated(handler, out _) != 0)
                return false;
            _ = toast.AddDismissed(dismissed, out _);

            hAppId = CreateHString(AppUserModelId);
            if (manager.CreateToastNotifierWithId(hAppId, out notifierPtr) != 0 || notifierPtr == 0)
                return false;
            var notifier = (IToastNotifier)Marshal.GetObjectForIUnknown(notifierPtr);
            if (notifier.Show(toastPtr) != 0)
                return false;

            // Keep toast + CCW delegates alive until dismissed or evicted from Action Center.
            List<nint>? evicted = null;
            lock (liveLock)
            {
                if (disposed)
                    return false;
                live.Add((toastPtr, handler, dismissed));
                toastPtr = 0;
                while (live.Count > MaxTrackedToasts)
                {
                    evicted ??= [];
                    evicted.Add(live[0].ToastPtr);
                    live.RemoveAt(0);
                }
            }
            if (evicted != null)
                foreach (var oldPtr in evicted)
                    ReleaseCom(oldPtr);
            return true;
        }
        catch (Exception) { return false; }
        finally
        {
            ReleaseHString(hXml);
            ReleaseHString(hAppId);
            ReleaseHString(hFactory);
            ReleaseHString(hManager);
            ReleaseCom(toastPtr);
            ReleaseCom(factoryPtr);
            ReleaseCom(docIoPtr);
            ReleaseCom(docPtr);
            ReleaseCom(notifierPtr);
            ReleaseCom(managerPtr);
        }
    }

    static string Escape(string text) => SecurityElement.Escape(text) ?? "";

    static nint CreateHString(string value)
    {
        if (WindowsCreateString(value, (uint)value.Length, out var hstr) != 0)
            throw new InvalidOperationException();
        return hstr;
    }

    static void ReleaseHString(nint hstr)
    {
        if (hstr != 0)
            _ = WindowsDeleteString(hstr);
    }

    static void ReleaseCom(nint ptr)
    {
        if (ptr != 0)
            Marshal.Release(ptr);
    }

    void ReleaseTracked(nint ptr)
    {
        if (ptr == 0)
            return;
        bool removed = false;
        lock (liveLock)
        {
            for (int i = 0; i < live.Count; i++)
            {
                if (live[i].ToastPtr == ptr)
                {
                    live.RemoveAt(i);
                    removed = true;
                    break;
                }
            }
        }
        if (removed)
            ReleaseCom(ptr);
    }

    public void Dispose()
    {
        List<nint> toRelease;
        lock (liveLock)
        {
            if (disposed)
                return;
            disposed = true;
            toRelease = live.Select(item => item.ToastPtr).ToList();
            live.Clear();
        }
        foreach (var ptr in toRelease)
            ReleaseCom(ptr);
    }
}
