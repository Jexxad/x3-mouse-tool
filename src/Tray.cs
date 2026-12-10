using System.Runtime.InteropServices;

namespace X3Tool;

// Notification-area icon on the main window's HWND (WinUI 3 has none built in).
sealed class Tray : IDisposable
{
    public record Item(string Text, bool Header = false, bool Checked = false, bool Enabled = true, Action? Click = null);

    const int WM_APP_TRAY = 0x8001, WM_LBUTTONUP = 0x0202, WM_RBUTTONUP = 0x0205, WM_CONTEXTMENU = 0x007B;
    const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_SHOWTIP = 0x80;
    static readonly uint TaskbarCreated = RegisterWindowMessageW("TaskbarCreated");

    readonly nint hwnd, icon;
    readonly SubclassProc proc; // kept alive: native code calls it
    readonly Func<IReadOnlyList<Item>> menu;
    readonly Action open;
    bool added;
    string tip = "X3 Mouse Tool";

    public Tray(nint hwnd, string iconPath, Func<IReadOnlyList<Item>> menu, Action open)
    {
        this.hwnd = hwnd; this.menu = menu; this.open = open;
        icon = LoadImageW(0, iconPath, 1 /*IMAGE_ICON*/, GetSystemMetrics(49), GetSystemMetrics(50), 0x10 /*LR_LOADFROMFILE*/);
        proc = WndProc;
        SetWindowSubclass(hwnd, proc, 1, 0);
        try { SetPreferredAppMode(1); FlushMenuThemes(); } catch (EntryPointNotFoundException) { } // dark menus follow the system theme
    }

    public bool Visible
    {
        get => added;
        set { if (value != added) { added = value; Notify(value ? NIM_ADD : NIM_DELETE); } }
    }

    public string Tip
    {
        get => tip;
        set { if (value == tip) return; tip = value; if (added) Notify(NIM_MODIFY); }
    }

    void Notify(int msg)
    {
        var d = new NotifyIconData
        {
            cbSize = Marshal.SizeOf<NotifyIconData>(), hWnd = hwnd, uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP, uCallbackMessage = WM_APP_TRAY, hIcon = icon,
            szTip = tip.Length > 127 ? tip[..127] : tip,
        };
        Shell_NotifyIconW(msg, ref d);
    }

    nint WndProc(nint h, uint msg, nint wp, nint lp, nuint id, nuint data)
    {
        if (msg == WM_APP_TRAY)
        {
            int ev = (int)(lp & 0xFFFF);
            if (ev == WM_LBUTTONUP) open();
            else if (ev is WM_RBUTTONUP or WM_CONTEXTMENU) ShowMenu();
            return 0;
        }
        if (msg == TaskbarCreated && added) Notify(NIM_ADD); // Explorer restarted
        return DefSubclassProc(h, msg, wp, lp);
    }

    void ShowMenu()
    {
        var items = menu();
        nint m = CreatePopupMenu();
        for (int i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Text == "-") { AppendMenuW(m, 0x800 /*MF_SEPARATOR*/, 0, null); continue; }
            uint flags = (it.Checked ? 0x8u : 0) | (it.Header || !it.Enabled ? 0x1u /*MF_GRAYED*/ : 0);
            AppendMenuW(m, flags, (nuint)(i + 1), it.Text);
        }
        GetCursorPos(out var pt);
        SetForegroundWindow(hwnd); // required so the menu closes when clicking elsewhere
        int cmd = TrackPopupMenuEx(m, 0x0100 /*TPM_RETURNCMD*/ | 0x0002 /*TPM_RIGHTBUTTON*/, pt.X, pt.Y, hwnd, 0);
        PostMessageW(hwnd, 0, 0, 0);
        DestroyMenu(m);
        if (cmd > 0) items[cmd - 1].Click?.Invoke();
    }

    public void Dispose()
    {
        Visible = false;
        RemoveWindowSubclass(hwnd, proc, 1);
        if (icon != 0) DestroyIcon(icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NotifyIconData
    {
        public int cbSize; public nint hWnd; public int uID, uFlags, uCallbackMessage; public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public int dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public int uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public int dwInfoFlags; public Guid guidItem; public nint hBalloonIcon;
    }
    struct Point { public int X, Y; }
    delegate nint SubclassProc(nint h, uint msg, nint wp, nint lp, nuint id, nuint data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIconW(int msg, ref NotifyIconData d);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint h, SubclassProc p, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint h, SubclassProc p, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint h, uint msg, nint wp, nint lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessageW(string s);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern nint LoadImageW(nint inst, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint h);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(nint m, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] static extern int TrackPopupMenuEx(nint m, uint flags, int x, int y, nint h, nint p);
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint m);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint h, uint msg, nint wp, nint lp);
    [DllImport("uxtheme.dll", EntryPoint = "#135")] static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] static extern void FlushMenuThemes();
}
