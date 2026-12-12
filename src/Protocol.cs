namespace X3Tool;

// Packet layouts reverse-engineered from the official X3.exe (Ghidra pseudocode):
// every packet is a HID feature report, byte 0 = report id/command, byte 1 = length,
// byte 2 = 0x01, trailing 16-bit big-endian sum of bytes 3..n as checksum.
static class Protocol
{
    public const ushort Vid = 0x1D57, PidWired = 0xFA61, PidDongle = 0xFA60;

    public static readonly string[] PollNames = ["125 Hz", "250 Hz", "500 Hz", "1000 Hz"];
    static readonly byte[] PollCode = [8, 4, 2, 1]; // report interval in ms

    // action id -> 3 device bytes (table at 0x41c4a8 in X3.exe)
    static readonly Dictionary<int, (byte, byte, byte)> ActionBytes = new()
    {
        [0] = (0x01, 0, 0), [1] = (0x02, 0, 0), [2] = (0x03, 0, 0), [3] = (0x04, 0, 0), [4] = (0x06, 0, 0),
        [5] = (0x05, 0, 0), [9] = (0x07, 0, 0), [10] = (0x08, 0, 0), [11] = (0x09, 0, 0), [12] = (0x0A, 0, 0),
        [13] = (0x0B, 0, 0), [14] = (0x0C, 0, 0), [6] = (0x0D, 0, 0), [7] = (0x0E, 0, 0), [8] = (0x0F, 0, 0),
        [16] = (0x11, 0, 0), [17] = (0x12, 0, 0), [19] = (0x13, 0, 0), [115] = (0x14, 0, 0), [21] = (0x2B, 0, 0),
        [22] = (0x10, 0, 3), [23] = (0x29, 0, 3), [54] = (0x34, 0, 0), [55] = (0x35, 0, 0), [56] = (0x36, 0, 0),
        [52] = (0x3C, 0, 0), [64] = (0x15, 0, 0), [67] = (0x16, 0, 0), [68] = (0x17, 0, 0), [65] = (0x18, 0, 0),
        [66] = (0x19, 0, 0), [71] = (0x1A, 0, 0), [69] = (0x1B, 0, 0), [70] = (0x1C, 0, 0), [88] = (0x1D, 0, 0),
        [87] = (0x1E, 0, 0), [81] = (0x11, 3, 0x12), [82] = (0x20, 0, 0), [83] = (0x21, 0, 0), [84] = (0x22, 0, 0),
        [89] = (0x23, 0, 0), [85] = (0x24, 0, 0), [80] = (0x25, 0, 0), [86] = (0x26, 0, 0),
        [32] = (0x11, 1, 0x1B), [33] = (0x11, 1, 0x06), [34] = (0x11, 1, 0x19), [35] = (0x11, 1, 0x12),
        [47] = (0x11, 1, 0x11), [36] = (0x11, 1, 0x16), [41] = (0x11, 1, 0x13), [37] = (0x11, 1, 0x09),
        [38] = (0x11, 1, 0x1C), [39] = (0x11, 1, 0x1D), [48] = (0x11, 1, 0x2E), [49] = (0x11, 1, 0x2D),
        [40] = (0x11, 1, 0x04), [43] = (0x11, 4, 0x2B), [44] = (0x11, 8, 0x07), [42] = (0x11, 4, 0x3D),
        [45] = (0x11, 8, 0x15), [46] = (0x11, 8, 0x0F), [50] = (0x11, 0x0A, 0x16),
    };

    public const int ActShortcut = 16, ActMacro = 17;

    // menu of the official app (ms_1_menu.xml + id chain at 0x412540)
    public static readonly (string Name, int Id)[] Actions =
    [
        ("Left Click", 1), ("Right Click", 2), ("Middle Button", 3), ("Forward", 4), ("Backward", 5),
        ("Double Click", 9), ("Fire Button", 10), ("Easy Aim", 22), ("LED Loop", 23),
        ("Shortcut…", ActShortcut), ("Macro…", ActMacro),
        ("Scroll Up", 11), ("Scroll Down", 12), ("Scroll Left", 13), ("Scroll Right", 14),
        ("DPI Cycle", 6), ("DPI +", 7), ("DPI -", 8),
        ("Media Player", 64), ("Play / Pause", 65), ("Stop", 66), ("Previous Track", 67), ("Next Track", 68),
        ("Volume Up", 69), ("Volume Down", 70), ("Mute", 71),
        ("Browser Home", 80), ("Browser Favorites", 81), ("Browser Forward", 82), ("Browser Back", 83),
        ("Browser Stop", 84), ("Browser Refresh", 85), ("Browser Search", 86), ("Email", 87), ("Calculator", 88),
        ("My Computer", 89),
        ("Cut", 32), ("Copy", 33), ("Paste", 34), ("Open", 35), ("Save", 36), ("Find", 37), ("Redo", 38),
        ("Select All", 40), ("Print", 41), ("Close Window", 42), ("Switch Window", 43), ("Show Desktop", 44),
        ("Run", 45), ("Lock PC", 46), ("Screen Capture", 50),
        ("Button Off", 0),
    ];

    // UI buttons 1..5 -> internal slots (ms_1_btn_key_1,2,3,8,7)
    public static readonly int[] UiSlots = [0, 1, 2, 7, 6];
    public static readonly int[] DefaultActions = [1, 2, 3, 6, 52, 8, 4, 5, 52, 0, 0, 0, 0, 0, 0, 0, 12, 11];

    static readonly uint[] DefaultStageColors = [0xff, 0xff00, 0xff0000, 0xffff, 0xffff00, 0xff00ff, 0x40ff, 0xffffff];

    static void Checksum(byte[] p, int end) // sum p[3..end) stored big-endian at p[end], p[end+1]
    {
        int sum = 0;
        for (int i = 3; i < end; i++) sum += p[i];
        p[end] = (byte)(sum >> 8);
        p[end + 1] = (byte)sum;
    }

    public static byte[] Reset() => [0x0C, 0x0A, 0x01, 0xFE, 0x01, 0xFE, 0, 0, 0, 0];

    public static byte[] Poll(Settings s)
    {
        byte c = PollCode[s.PollIndex];
        return [0x06, 0x09, 0x01, c, (byte)~c, 0, 0, 0, 0];
    }

    public static byte[] Dpi(Settings s)
    {
        var p = new byte[0x38];
        p[0] = 0x04; p[1] = 0x38; p[2] = 0x01;
        p[3] = (byte)s.LiftOff;
        p[4] = (byte)(s.Ripple ? 1 : 0);
        for (int i = 0; i < 8; i++)
            if (i < s.Dpi.Length) p[5] |= (byte)(1 << i); // enabled-stage mask
        p[6] = (byte)(s.AngleSnap ? 1 : 0);
        p[7] = (byte)(s.MotionSync ? 1 : 0);
        for (int i = 0; i < s.Dpi.Length; i++)
        {
            int v = s.Dpi[i] / 50 - 1; // stored as DPI/50, sent minus one
            p[8 + i] = (byte)v;
            p[16 + i] = (byte)(v >> 8);
        }
        p[24] = (byte)(s.ActiveStage + 1);
        for (int i = 0; i < 8; i++)
        {
            uint c = DefaultStageColors[i];
            p[25 + i * 3] = (byte)c; p[26 + i * 3] = (byte)(c >> 8); p[27 + i * 3] = (byte)(c >> 16);
        }
        p[49] = 1;
        Checksum(p, 50);
        return p;
    }

    // Lighting + power + debounce share report 0x05. The X3 UI hides lighting, so its
    // fields keep the official defaults: mode 0 (byte 3), breath speed 6, blue. Brightness
    // only counts in modes 1 and 9; otherwise the official app sends 8 in its place.
    public static byte[] Power(Settings s)
    {
        const int breath = 6;
        int sleep = s.DeepSleepMin;
        var p = new byte[0x0F];
        p[0] = 0x05; p[1] = 0x0F; p[2] = 0x01;
        p[4] = (byte)((sleep & 0xF0) | (9 - breath));
        p[5] = (byte)((sleep << 4) | 8);
        p[6] = 0; p[7] = 0; p[8] = 0xFF;
        p[9] = (byte)s.LightOff;
        p[10] = (byte)s.DebounceMs;
        Checksum(p, 11);
        return p;
    }

    public static byte[] Buttons(Settings s)
    {
        var p = new byte[0x3B];
        p[0] = 0x08; p[1] = 0x3B; p[2] = 0x01;
        for (int slot = 0; slot < 18; slot++)
        {
            var b = s.Buttons[slot];
            var (b0, b1, b2) = ActionBytes.TryGetValue(b.Action, out var t) ? t : ActionBytes[0];
            if (b.Action == ActShortcut) { b1 = b.Modifiers; b2 = b.Key; }
            else if (b.Action == ActMacro) { b1 = 0; b2 = (byte)(slot + 1); }
            p[3 + slot * 3] = b0; p[4 + slot * 3] = b1; p[5 + slot * 3] = b2;
        }
        Checksum(p, 57);
        return p;
    }

    public const int MaxMacroEvents = 46;

    public static byte[] Macro(int slot, Macro m)
    {
        var p = new byte[0x83];
        p[0] = 0x09; p[1] = 0x83; p[2] = (byte)(slot + 1);
        p[3] = (byte)m.Mode;
        p[7] = (byte)Math.Clamp(m.Loops, 1, 255);
        int i = 29, extra = 0, count = 0;
        foreach (var e in m.Events.Take(MaxMacroEvents))
        {
            if (i + 1 >= 129) break;
            byte flag = e.Up ? (byte)0x01 : (byte)0x81;
            int d = e.DelayMs;
            if (d >= 0x4F7 && extra >= 10) d = 1270; // shortcut: official app duplicates events past 10 long delays; clamp instead
            if (d < 0x4F7)
            {
                if (d == 0) d = 1;
                p[i] = (byte)((int)(d / 10f + 0.5f) | flag); p[i + 1] = e.Code; i += 2; count++;
            }
            else
            {
                int rem = d % 200, q = d / 200;
                if (rem == 0) rem = 1;
                p[i] = (byte)((int)(rem / 10f + 0.5f) | flag); p[i + 1] = e.Code; i += 2; count++;
                if (i + 1 >= 129) break;
                p[i] = (byte)q; p[i + 1] = 0x03; i += 2; extra++; count++;
            }
        }
        p[28] = (byte)count;
        Checksum(p, 129);
        return p;
    }

    // 131-byte macro report is sent as three 64-byte chunks of 60 data bytes (from byte 3)
    public static byte[][] MacroChunks(byte[] macro, bool wireless)
    {
        var data = new byte[180];
        Array.Copy(macro, 3, data, 0, 128);
        var chunks = new byte[3][];
        for (int k = 0; k < 3; k++)
        {
            var c = new byte[0x40];
            c[0] = 0x09;
            c[1] = wireless && k == 2 ? (byte)0x0C : (byte)0x40;
            c[2] = macro[2];
            c[3] = (byte)k;
            Array.Copy(data, k * 60, c, 4, 60);
            chunks[k] = c;
        }
        return chunks;
    }

    // VK -> HID usage (table at 0x41bf00 in X3.exe)
    static readonly (int Vk, byte Hid)[] VkHid =
    [
        (0x41,0x04),(0x42,0x05),(0x43,0x06),(0x44,0x07),(0x45,0x08),(0x46,0x09),(0x47,0x0A),(0x48,0x0B),(0x49,0x0C),
        (0x4A,0x0D),(0x4B,0x0E),(0x4C,0x0F),(0x4D,0x10),(0x4E,0x11),(0x4F,0x12),(0x50,0x13),(0x51,0x14),(0x52,0x15),
        (0x53,0x16),(0x54,0x17),(0x55,0x18),(0x56,0x19),(0x57,0x1A),(0x58,0x1B),(0x59,0x1C),(0x5A,0x1D),
        (0x31,0x1E),(0x32,0x1F),(0x33,0x20),(0x34,0x21),(0x35,0x22),(0x36,0x23),(0x37,0x24),(0x38,0x25),(0x39,0x26),
        (0x30,0x27),(0x0D,0x28),(0x1B,0x29),(0x08,0x2A),(0x09,0x2B),(0x20,0x2C),(0xBD,0x2D),(0xBB,0x2E),(0xDB,0x2F),
        (0xDD,0x30),(0xDC,0x31),(0xBA,0x33),(0xDE,0x34),(0xC0,0x35),(0xBC,0x36),(0xBE,0x37),(0xBF,0x38),(0x14,0x39),
        (0x70,0x3A),(0x71,0x3B),(0x72,0x3C),(0x73,0x3D),(0x74,0x3E),(0x75,0x3F),(0x76,0x40),(0x77,0x41),(0x78,0x42),
        (0x79,0x43),(0x7A,0x44),(0x7B,0x45),(0x2C,0x46),(0x91,0x47),(0x13,0x48),(0x2D,0x49),(0x24,0x4A),(0x21,0x4B),
        (0x2E,0x4C),(0x23,0x4D),(0x22,0x4E),(0x27,0x4F),(0x25,0x50),(0x28,0x51),(0x26,0x52),(0x90,0x53),(0x6F,0x54),
        (0x6A,0x55),(0x6D,0x56),(0x6B,0x57),(0x61,0x59),(0x62,0x5A),(0x63,0x5B),(0x64,0x5C),(0x65,0x5D),(0x66,0x5E),
        (0x67,0x5F),(0x68,0x60),(0x69,0x61),(0x60,0x62),(0x6E,0x63),(0x5D,0x65),
        (0xA2,0xE0),(0xA0,0xE1),(0xA4,0xE2),(0x5B,0xE3),(0xA3,0xE4),(0xA1,0xE5),(0xA5,0xE6),(0x5C,0xE7),
    ];

    public static byte? HidFromVk(int vk)
    {
        vk = vk switch { 0x11 => 0xA2, 0x10 => 0xA0, 0x12 => 0xA4, _ => vk }; // generic Ctrl/Shift/Alt -> left
        foreach (var (v, h) in VkHid) if (v == vk) return h;
        return null;
    }

    public static readonly (string Name, byte Code)[] MouseCodes =
        [("Mouse Left", 0xF1), ("Mouse Right", 0xF2), ("Mouse Middle", 0xF3), ("Mouse Back", 0xF4), ("Mouse Forward", 0xF5)]; // X3.exe FUN_00402a50: F4 Backward, F5 Forward

    public static string CodeName(byte code)
    {
        foreach (var (n, c) in MouseCodes) if (c == code) return n;
        foreach (var (v, h) in VkHid) if (h == code) return ((Windows.System.VirtualKey)v).ToString();
        return $"0x{code:X2}";
    }

    public static string ModifierText(byte m) =>
        string.Concat((m & 1) != 0 ? "Ctrl+" : "", (m & 2) != 0 ? "Shift+" : "", (m & 4) != 0 ? "Alt+" : "", (m & 8) != 0 ? "Win+" : "");
}
