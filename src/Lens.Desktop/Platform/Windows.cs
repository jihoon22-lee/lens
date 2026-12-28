using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Interop;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

namespace Lens.Desktop.Platform;

internal static class Windows
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
        public void Offset(int x, int y)
        {
            Left += x;
            Right += x;
            Top += y;
            Bottom += y;
        }
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint hwnd, int index, nint value);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd, int id, uint mods, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, uint attr, ref int color, int size);
    public static nint Handle(Window window) => new WindowInteropHelper(window).Handle;
    static int ColorRef(Color color) => color.R | (color.G << 8) | (color.B << 16);
    public static void TitleBar(Window window)
    {
        var handle = Handle(window);
        if (handle == 0 || window.AllowsTransparency || window.WindowStyle == WindowStyle.None)
            return;
        var page = ((SolidColorBrush)Views.Ui.B("Page")).Color;
        var stroke = ((SolidColorBrush)Views.Ui.B("Stroke")).Color;
        var dark = page.R < 125 ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        var corner = 2; // DWMWCP_ROUND
        _ = DwmSetWindowAttribute(handle, 33, ref corner, sizeof(int));
        var border = ColorRef(stroke);
        _ = DwmSetWindowAttribute(handle, 34, ref border, sizeof(int));
        var caption = ColorRef(page);
        _ = DwmSetWindowAttribute(handle, 35, ref caption, sizeof(int));
    }

    public const int Shortcut = 0x4c45;
    public static bool Register(nint hwnd, uint modifiers = 0x0003, uint key = 0x4c) =>
        RegisterHotKey(hwnd, Shortcut, (modifiers & 0x000F) | 0x4000, key);
    public static void Unregister(nint hwnd) => UnregisterHotKey(hwnd, Shortcut);
    public static string FormatHotkey(uint modifiers, uint key)
    {
        List<string> parts = [];
        if ((modifiers & 0x0002) != 0)
            parts.Add("Ctrl");
        if ((modifiers & 0x0001) != 0)
            parts.Add("Alt");
        if ((modifiers & 0x0004) != 0)
            parts.Add("Shift");
        if ((modifiers & 0x0008) != 0)
            parts.Add("Win");
        parts.Add(((char)key).ToString());
        return string.Join(" + ", parts);
    }
    public static Bounds Rect(nint hwnd)
    {
        GetWindowRect(hwnd, out var r);
        return r;
    }
    public static void PassThrough(nint hwnd, bool value)
    {
        var old = GetWindowLongPtrW(hwnd, -20);
        var style = old | 0x80; // tool window
        SetWindowLongPtrW(hwnd, -20, value ? style | 0x20 : style & ~0x20);
    }

    public static void Level(nint hwnd, bool top, bool peek = false)
    {
        // Do not activate a window while refreshing it or changing its placement.
        if (!top)
            SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x13);
        SetWindowPos(hwnd, top ? -1 : peek ? 0 : 1, 0, 0, 0, 0, 0x13);
    }
    public static string MonitorSignature() =>
        MonitorSignature(Forms.Screen.AllScreens.Select(s => (s.Bounds, s.WorkingArea)));

    internal static string MonitorSignature(IEnumerable<(System.Drawing.Rectangle Bounds, System.Drawing.Rectangle Work)> screens)
    {
        var parts = screens
            .OrderBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y)
            .ThenBy(s => s.Bounds.Width).ThenBy(s => s.Bounds.Height)
            .Select(s => $"{s.Bounds.X},{s.Bounds.Y},{s.Bounds.Width}x{s.Bounds.Height}/{s.Work.X},{s.Work.Y},{s.Work.Width}x{s.Work.Height}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts)));
        return Convert.ToHexString(hash)[..16];
    }

    public static void ApplyDpiChange(nint hwnd, nint lParam)
    {
        if (lParam == 0)
            return;
        var suggested = Marshal.PtrToStructure<Bounds>(lParam);
        if (suggested.Width >= 100 && suggested.Height >= 60)
            SetWindowPos(hwnd, 0, suggested.Left, suggested.Top, suggested.Width, suggested.Height, 0x14);
    }

    public static Position Measure(nint hwnd, Position p, string? topology = null)
    {
        var r = Rect(hwnd);
        if (r.Width < 100 || r.Height < 60 || r.Left < -30000)
            return p;
        var measured = p with
        {
            Placed = true,
            X = r.Left,
            Y = r.Top,
            Width = r.Width,
            Height = r.Height,
            Dpi = Math.Max(48, GetDpiForWindow(hwnd))
        };
        return string.IsNullOrEmpty(topology) ? measured : measured.RememberTopology(topology);
    }

    public static void Move(nint hwnd, Position p, int offset = 0, string? topology = null)
    {
        var effective = topology != null ? p.ForTopology(topology) : p;
        var monitor = (effective.Placed ? Forms.Screen.FromRectangle(new(effective.X, effective.Y, effective.Width, effective.Height)) : Forms.Screen.PrimaryScreen)
            ?? Forms.Screen.AllScreens[0];
        var work = monitor.WorkingArea;
        if (Forms.Screen.FromHandle(hwnd).DeviceName != monitor.DeviceName)
        {
            // Windows reports the DPI of the monitor containing the window.
            // Move first so that restoring a saved size uses the destination DPI.
            SetWindowPos(hwnd, 0, work.Left, work.Top, 0, 0, 0x15);
        }
        var target = Placement(effective, work, GetDpiForWindow(hwnd), offset);
        SetWindowPos(hwnd, 0, target.X, target.Y, target.Width, target.Height, 0x14);
    }

    internal static System.Drawing.Rectangle Placement(Position p, System.Drawing.Rectangle work, double dpi, int offset)
    {
        var ratio = Math.Max(48, dpi) / p.Dpi;
        var width = Math.Clamp((int)Math.Round(p.Width * ratio), 160, Math.Max(work.Width, 160));
        var height = Math.Clamp((int)Math.Round(p.Height * ratio), 84, Math.Max(work.Height, 84));
        var x = p.Placed ? p.X : work.Right - width - 28 - offset % 6 * 26;
        var y = p.Placed ? p.Y : work.Top + 36 + offset % 6 * 44;
        return new(Math.Clamp(x, work.Left, Math.Max(work.Left, work.Right - width)),
            Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height)), width, height);
    }

    public static void Snap(nint hwnd, nint ptr, IEnumerable<nint> neighbors)
    {
        var r = Marshal.PtrToStructure<Bounds>(ptr);
        var work = Forms.Screen.FromRectangle(new(r.Left, r.Top, r.Width, r.Height)).WorkingArea;
        var tolerance = (int)Math.Round(GetDpiForWindow(hwnd) * 10.0 / 96);
        int x = tolerance + 1, y = tolerance + 1;
        void Choose(ref int value, params int[] choices)
        {
            foreach (int i in choices)
                if (Math.Abs(i) < Math.Abs(value))
                    value = i;
        }
        Choose(ref x, work.Left - r.Left, work.Right - r.Right);
        Choose(ref y, work.Top - r.Top, work.Bottom - r.Bottom);
        foreach (var id in neighbors)
        {
            var b = Rect(id);
            if (r.Top < b.Bottom + tolerance && r.Bottom > b.Top - tolerance)
                Choose(ref x, b.Left - r.Left, b.Right - r.Right, b.Left - r.Right, b.Right - r.Left);
            if (r.Left < b.Right + tolerance && r.Right > b.Left - tolerance)
                Choose(ref y, b.Top - r.Top, b.Bottom - r.Bottom, b.Bottom - r.Top, b.Top - r.Bottom);
        }
        r.Offset(Math.Abs(x) <= tolerance ? x : 0, Math.Abs(y) <= tolerance ? y : 0);
        Marshal.StructureToPtr(r, ptr, false);
    }

    public static void SnapResize(nint hwnd, ref Bounds r, IEnumerable<nint> neighbors, bool left, bool right, bool top, bool bottom)
    {
        var work = Forms.Screen.FromRectangle(new(r.Left, r.Top, Math.Max(1, r.Width), Math.Max(1, r.Height))).WorkingArea;
        var tolerance = (int)Math.Round(GetDpiForWindow(hwnd) * 10.0 / 96);
        int dl = tolerance + 1, dr = tolerance + 1, dt = tolerance + 1, db = tolerance + 1;
        static void Pick(ref int best, params int[] candidates)
        {
            foreach (int d in candidates)
                if (Math.Abs(d) < Math.Abs(best))
                    best = d;
        }
        if (left)
            Pick(ref dl, work.Left - r.Left);
        if (right)
            Pick(ref dr, work.Right - r.Right);
        if (top)
            Pick(ref dt, work.Top - r.Top);
        if (bottom)
            Pick(ref db, work.Bottom - r.Bottom);
        foreach (var id in neighbors)
        {
            var b = Rect(id);
            if (r.Top < b.Bottom + tolerance && r.Bottom > b.Top - tolerance)
            {
                if (left)
                    Pick(ref dl, b.Left - r.Left, b.Right - r.Left);
                if (right)
                    Pick(ref dr, b.Left - r.Right, b.Right - r.Right);
            }
            if (r.Left < b.Right + tolerance && r.Right > b.Left - tolerance)
            {
                if (top)
                    Pick(ref dt, b.Top - r.Top, b.Bottom - r.Top);
                if (bottom)
                    Pick(ref db, b.Top - r.Bottom, b.Bottom - r.Bottom);
            }
        }
        if (left && Math.Abs(dl) <= tolerance && r.Right - (r.Left + dl) >= 155)
            r.Left += dl;
        if (right && Math.Abs(dr) <= tolerance && r.Right + dr - r.Left >= 155)
            r.Right += dr;
        if (top && Math.Abs(dt) <= tolerance && r.Bottom - (r.Top + dt) >= 84)
            r.Top += dt;
        if (bottom && Math.Abs(db) <= tolerance && r.Bottom + db - r.Top >= 84)
            r.Bottom += db;
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
#if LENS_QA
    const string AutoName="LensDesktopWidgetsQA";
#else
    const string AutoName = "LensDesktopWidgets";
#endif
    static string AutoCommand => '"' + Environment.ProcessPath + "\" --tray";
    public static bool Startup
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(AutoName) as string == AutoCommand;
        }
    }
    public static void SetStartup(bool value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (value)
        {
            if (key.GetValue(AutoName) != null && !Startup)
                throw new IOException("시작 프로그램 이름이 다른 앱에서 사용 중입니다.");
            key.SetValue(AutoName, AutoCommand);
        }
        else if (Startup)
            key.DeleteValue(AutoName, false);
    }
}
