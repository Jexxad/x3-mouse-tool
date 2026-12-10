namespace X3Tool;

// Sends only the sections whose bytes differ from what the mouse last accepted,
// with the official app's timing: wired = one write, 2.4 GHz = retry until the mouse acks.
sealed class Applier(MouseDevice dev)
{
    readonly SemaphoreSlim ack = new(0);

    public void OnDeviceEvent(int code, int value)
    {
        if (code == 0x5010 && (value & 0xFF) == 0) ack.Release(); // write acknowledged
    }

    public static List<(string Key, byte[] Packet, int Slot)> Sections(Settings s)
    {
        var list = new List<(string, byte[], int)>
        {
            ("dpi", Protocol.Dpi(s), -1),
            ("power", Protocol.Power(s), -1),
            ("poll", Protocol.Poll(s), -1),
            ("buttons", Protocol.Buttons(s), -1),
        };
        for (int slot = 0; slot < 18; slot++)
            if (s.Buttons[slot].Action == Protocol.ActMacro)
                list.Add(($"macro{slot}", Protocol.Macro(slot, s.Buttons[slot].Macro), slot));
        return list;
    }

    public static List<(string Key, byte[] Packet, int Slot)> Pending(Settings s, Store store) =>
        Sections(s).Where(x => !store.Sent.TryGetValue(x.Key, out var b) || !b.AsSpan().SequenceEqual(x.Packet)).ToList();

    /// <summary>Returns the keys that failed.</summary>
    public List<string> Apply(Settings s, Store store, bool reset, Action<string> progress)
    {
        var failed = new List<string>();
        if (reset)
        {
            progress("Factory reset…");
            if (!Send(Protocol.Reset())) { failed.Add("reset"); return failed; }
            store.Sent.Clear();
        }
        foreach (var (key, packet, _) in Pending(s, store))
        {
            progress($"Sending {key}…");
            bool ok = packet[0] == 0x09 ? SendMacro(packet) : Send(packet);
            if (ok) store.Sent[key] = packet; else failed.Add(key);
        }
        store.Settings = s.Clone();
        store.Save();
        return failed;
    }

    // One section outside Apply (tray DPI switch). Caller saves the store.
    public bool SendSection(string key, byte[] packet, Store store)
    {
        bool ok = Send(packet);
        if (ok) store.Sent[key] = packet;
        return ok;
    }

    bool Send(byte[] p)
    {
        if (!dev.Wireless)
        {
            bool ok = dev.SetFeature(p);
            if (ok) Thread.Sleep(500);
            return ok;
        }
        while (ack.Wait(0)) { }
        for (int i = 0; i < 10; i++)
        {
            dev.SetFeature(p);
            if (ack.Wait(500)) return true;
        }
        return false;
    }

    bool SendMacro(byte[] macro)
    {
        var chunks = Protocol.MacroChunks(macro, dev.Wireless);
        if (!dev.Wireless)
        {
            foreach (var c in chunks)
            {
                if (!dev.SetFeature(c)) return false;
                Thread.Sleep(200);
            }
            Thread.Sleep(500);
            return true;
        }
        while (ack.Wait(0)) { }
        for (int round = 0; round < 10; round++)
        {
            foreach (var c in chunks)
            {
                dev.SetFeature(c);
                Thread.Sleep(1000);
            }
            if (ack.Wait(0)) return true;
        }
        return false;
    }
}
