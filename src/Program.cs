using System.Runtime.InteropServices;

namespace X3Tool;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest.Run();
        if (args.Contains("--list"))
        {
            AttachConsole(-1);
            foreach (var i in MouseDevice.Enumerate())
                Console.WriteLine($"PID {i.Pid:X4} page 0x{i.UsagePage:X2} usage 0x{i.Usage:X2} feature {i.FeatureLen} input {i.InputLen}  {i.Path}");
            return 0;
        }
        if (args.Contains("--listen")) // read-only: print mouse events for 10 s
        {
            AttachConsole(-1);
            using var dev = MouseDevice.Open();
            if (dev is null) { Console.WriteLine("mouse not found"); return 1; }
            Console.WriteLine(dev.Wireless ? "2.4 GHz dongle" : "wired");
            dev.Event += (c, v) => Console.WriteLine($"event 0x{c:X4} value 0x{v:X4}");
            Thread.Sleep(10000);
            return 0;
        }
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Microsoft.UI.Xaml.Application.Start(_ =>
        {
            var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(q));
            new App();
        });
        return 0;
    }

    [DllImport("kernel32.dll")] public static extern bool AttachConsole(int pid);
}

// Packet checks against values read from the official app's code.
static class SelfTest
{
    public static int Run()
    {
        Program.AttachConsole(-1);
        int fails = 0;
        void Eq(string name, byte[] got, byte[] want)
        {
            bool ok = got.AsSpan().SequenceEqual(want);
            if (!ok) fails++;
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {name}{(ok ? "" : $"\n  got  {Convert.ToHexString(got)}\n  want {Convert.ToHexString(want)}")}");
        }
        void True(string name, bool cond) { if (!cond) fails++; Console.WriteLine($"{(cond ? "ok  " : "FAIL")} {name}"); }

        var s = new Settings();
        Eq("reset", Protocol.Reset(), [0x0C, 0x0A, 0x01, 0xFE, 0x01, 0xFE, 0, 0, 0, 0]);
        Eq("poll 1000 Hz", Protocol.Poll(s), [0x06, 0x09, 0x01, 0x01, 0xFE, 0, 0, 0, 0]);
        s.PollIndex = 0;
        Eq("poll 125 Hz", Protocol.Poll(s), [0x06, 0x09, 0x01, 0x08, 0xF7, 0, 0, 0, 0]);

        var d = Protocol.Dpi(new Settings());
        True("dpi length/header", d.Length == 0x38 && d[0] == 4 && d[1] == 0x38 && d[2] == 1);
        True("dpi 800 -> 15", d[8] == 15 && d[16] == 0);
        True("dpi 26000 -> 519", d[13] == (519 & 0xFF) && d[21] == 519 >> 8);
        True("dpi stage mask 6 stages", d[5] == 0x3F);
        True("dpi active stage 2", d[24] == 2);
        True("dpi checksum", (d[50] << 8 | d[51]) == d.Skip(3).Take(47).Sum(b => b));

        var p = Protocol.Power(new Settings()); // sleep 10, light-off 1, debounce 4
        Eq("power defaults", p, [0x05, 0x0F, 0x01, 0x00, 0x03, 0xA8, 0x00, 0x00, 0xFF, 0x01, 0x04,
            0x01, 0xAF, 0, 0]); // 0x03+0xA8+0xFF+0x01+0x04 = 0x1AF

        var b = Protocol.Buttons(new Settings());
        True("buttons length", b.Length == 0x3B);
        True("left -> 02", b[3] == 0x02);
        True("slot 6 forward -> 06, slot 7 backward -> 05", b[3 + 18] == 0x06 && b[3 + 21] == 0x05);
        var ss = new Settings();
        ss.Buttons[1] = new ButtonSlot { Action = Protocol.ActShortcut, Modifiers = 1, Key = 0x06 };
        ss.Buttons[2] = new ButtonSlot { Action = Protocol.ActMacro };
        var b2 = Protocol.Buttons(ss);
        True("shortcut Ctrl+C", b2[6] == 0x11 && b2[7] == 1 && b2[8] == 0x06);
        True("macro slot 3", b2[9] == 0x12 && b2[10] == 0 && b2[11] == 3);
        True("buttons checksum", (b2[57] << 8 | b2[58]) == b2.Skip(3).Take(54).Sum(x => x));

        var m = new Macro { Loops = 2, Events = [new() { Code = 0x04, DelayMs = 50 }, new() { Code = 0x04, Up = true, DelayMs = 2000 }] };
        var mp = Protocol.Macro(0, m);
        True("macro header", mp.Length == 0x83 && mp[0] == 9 && mp[1] == 0x83 && mp[2] == 1 && mp[7] == 2);
        True("macro press 50ms", mp[29] == (5 | 0x81) && mp[30] == 0x04);
        True("macro long delay split", mp[31] == (1 | 0x01) && mp[32] == 0x04 && mp[33] == 10 && mp[34] == 0x03);
        True("macro count", mp[28] == 3);
        var ch = Protocol.MacroChunks(mp, wireless: true);
        True("macro chunks", ch.Length == 3 && ch.All(c => c.Length == 64 && c[0] == 9) && ch[2][1] == 0x0C && ch[0][1] == 0x40 && ch[1][3] == 1);
        True("chunk payload", ch[0][4] == mp[3] && ch[0][63] == mp[62] && ch[1][4] == mp[63]);

        True("unique names", Store.Unique("A", ["a", "A (2)"]) == "A (3)" && Store.Unique(" B ", ["A"]) == "B");
        Console.WriteLine(fails == 0 ? "all passed" : $"{fails} failed");
        return fails == 0 ? 0 : 1;
    }
}
