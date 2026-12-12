using System.Runtime.InteropServices;

namespace X3Tool;

// System-wide keyboard + mouse-button hook for macro recording, in any app including this one.
// Input still reaches its target.
// Hooks live on their own thread with a plain GetMessage loop: the WinUI UI thread's loop
// does not reliably deliver low-level hook callbacks. onInput runs on that hook thread.
sealed class InputHook : IDisposable
{
    delegate nint Proc(int code, nint wParam, nint lParam);
    readonly Proc keyProc, mouseProc; // kept as fields so the GC doesn't free them while hooked
    readonly Action<byte, bool> onInput;
    readonly int ix0, iy0, ix1, iy1; // screen pixels of the Record/Stop button; clicks there are skipped
    uint threadId;

    // skip: the Record/Stop button in window-client DIPs; scale: XamlRoot.RasterizationScale
    public InputHook(Action<byte, bool> onInput, Windows.Foundation.Rect skip, double scale)
    {
        this.onInput = onInput;
        var o = new Point();
        ClientToScreen(GetForegroundWindow(), ref o); // the app, since Record was just clicked
        ix0 = o.X + (int)(skip.X * scale); iy0 = o.Y + (int)(skip.Y * scale);
        ix1 = ix0 + (int)Math.Ceiling(skip.Width * scale); iy1 = iy0 + (int)Math.Ceiling(skip.Height * scale);
        keyProc = OnKey; mouseProc = OnMouse;
        var ready = new ManualResetEventSlim();
        new Thread(() =>
        {
            threadId = GetCurrentThreadId();
            nint k = SetWindowsHookExW(13 /*WH_KEYBOARD_LL*/, keyProc, 0, 0);
            nint m = SetWindowsHookExW(14 /*WH_MOUSE_LL*/, mouseProc, 0, 0);
            ready.Set();
            while (GetMessageW(out _, 0, 0, 0) > 0) { }
            if (k != 0) UnhookWindowsHookEx(k);
            if (m != 0) UnhookWindowsHookEx(m);
        }) { IsBackground = true, Name = "macro record hook" }.Start();
        ready.Wait();
    }

    nint OnKey(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            int vk = Marshal.ReadInt32(lParam);
            bool up = wParam is 0x101 or 0x105; // WM_KEYUP, WM_SYSKEYUP
            if (Protocol.HidFromVk(vk) is { } hid) onInput(hid, up);
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    nint OnMouse(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            // MSLLHOOKSTRUCT: POINT pt (8 bytes), DWORD mouseData (high word = X button 1/2)
            int msg = (int)wParam, x = Marshal.ReadInt32(lParam), y = Marshal.ReadInt32(lParam, 4);
            int xb = (Marshal.ReadInt32(lParam, 8) >> 16) & 0xFFFF;
            (byte c, bool up)? ev = msg switch
            {
                0x201 => (0xF1, false), 0x202 => (0xF1, true),
                0x204 => (0xF2, false), 0x205 => (0xF2, true),
                0x207 => (0xF3, false), 0x208 => (0xF3, true),
                0x20B => (xb == 1 ? (byte)0xF4 : (byte)0xF5, false),
                0x20C => (xb == 1 ? (byte)0xF4 : (byte)0xF5, true),
                _ => null,
            };
            bool onStop = x >= ix0 && x < ix1 && y >= iy0 && y < iy1;
            if (ev is { } e && !onStop) onInput(e.c, e.up);
        }
        return CallNextHookEx(0, code, wParam, lParam);
    }

    public void Dispose() => PostThreadMessageW(threadId, 0x12 /*WM_QUIT*/, 0, 0);

    struct Point { public int X, Y; }
    struct Msg { public nint hwnd; public uint message; public nint wParam, lParam; public uint time; public Point pt; }
    [DllImport("user32.dll")] static extern int GetMessageW(out Msg m, nint hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, uint msg, nint w, nint l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int id, Proc fn, nint mod, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref Point p);
}
