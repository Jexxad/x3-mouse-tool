using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace X3Tool;

static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct HiddAttributes { public int Size; public ushort VendorId, ProductId, Version; }

    [StructLayout(LayoutKind.Sequential)]
    public struct HidpCaps
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] public ushort[] Rest;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceInterfaceData { public int Size; public Guid ClassGuid; public int Flags; public nint Reserved; }

    [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref HiddAttributes a);
    [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out nint data);
    [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")] public static extern int HidP_GetCaps(nint data, out HidpCaps caps);
    [DllImport("hid.dll", SetLastError = true)] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    public static extern nint SetupDiGetClassDevsW(ref Guid g, nint enumerator, nint hwnd, int flags);
    [DllImport("setupapi.dll")]
    public static extern bool SetupDiEnumDeviceInterfaces(nint set, nint info, ref Guid g, int index, ref DeviceInterfaceData d);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    public static extern bool SetupDiGetDeviceInterfaceDetailW(nint set, ref DeviceInterfaceData d, nint detail, int size, out int required, nint info);
    [DllImport("setupapi.dll")] public static extern bool SetupDiDestroyDeviceInfoList(nint set);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint sa, uint disposition, uint flags, nint template);
}

sealed record HidInterface(string Path, ushort Pid, ushort UsagePage, ushort Usage, int FeatureLen, int InputLen);

// One connected mouse: a feature-report handle for writes and an input-report reader for events.
sealed class MouseDevice : IDisposable
{
    public bool Wireless { get; }
    readonly SafeFileHandle feature;
    readonly int featureLen;
    readonly FileStream? input;
    readonly CancellationTokenSource stop = new();

    /// <summary>(code, value) from input report 0x03: 0x1000 DPI stage, 0x4010 status, 0x5010 ack…</summary>
    public event Action<int, int>? Event;
    public event Action? Lost;

    MouseDevice(bool wireless, SafeFileHandle feature, int featureLen, FileStream? input)
    {
        Wireless = wireless; this.feature = feature; this.featureLen = featureLen; this.input = input;
    }

    public static List<HidInterface> Enumerate()
    {
        var list = new List<HidInterface>();
        Native.HidD_GetHidGuid(out var guid);
        nint set = Native.SetupDiGetClassDevsW(ref guid, 0, 0, 0x12); // PRESENT | DEVICEINTERFACE
        if (set == -1) return list;
        try
        {
            var d = new Native.DeviceInterfaceData { Size = Marshal.SizeOf<Native.DeviceInterfaceData>() };
            for (int i = 0; Native.SetupDiEnumDeviceInterfaces(set, 0, ref guid, i, ref d); i++)
            {
                Native.SetupDiGetDeviceInterfaceDetailW(set, ref d, 0, 0, out int size, 0);
                if (size <= 0) continue;
                nint buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!Native.SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, size, out _, 0)) continue;
                    string path = Marshal.PtrToStringUni(buf + 4)!;
                    if (!path.Contains("vid_1d57", StringComparison.OrdinalIgnoreCase)) continue;
                    if (Probe(path) is { } info) list.Add(info);
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { Native.SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    static HidInterface? Probe(string path)
    {
        using var h = Native.CreateFileW(path, 0, 3, 0, 3, 0, 0); // no access needed for attributes/caps
        if (h.IsInvalid) return null;
        var a = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
        if (!Native.HidD_GetAttributes(h, ref a) || a.VendorId != Protocol.Vid) return null;
        if (a.ProductId is not (Protocol.PidWired or Protocol.PidDongle)) return null;
        if (!Native.HidD_GetPreparsedData(h, out nint pp)) return null;
        try
        {
            if (Native.HidP_GetCaps(pp, out var c) != 0x110000) return null; // HIDP_STATUS_SUCCESS
            return new(path, a.ProductId, c.UsagePage, c.Usage, c.FeatureReportByteLength, c.InputReportByteLength);
        }
        finally { Native.HidD_FreePreparsedData(pp); }
    }

    /// <summary>Opens the wired mouse if present, else the 2.4 GHz dongle (same preference as the official app).</summary>
    public static MouseDevice? Open()
    {
        var all = Enumerate();
        foreach (var pid in new[] { Protocol.PidWired, Protocol.PidDongle })
        {
            var ifs = all.Where(i => i.Pid == pid).ToList();
            // official hiddriver.dll: feature collection = usage page 0x0B, input collection = usage page 0x0A
            var feat = ifs.FirstOrDefault(i => i.UsagePage == 0x0B && i.Usage == 0)
                       ?? ifs.FirstOrDefault(i => i.FeatureLen >= 0x40);
            if (feat is null) continue;
            var fh = Native.CreateFileW(feat.Path, 0xC0000000, 3, 0, 3, 0, 0);
            if (fh.IsInvalid) { fh.Dispose(); continue; }

            FileStream? input = null;
            var inf = ifs.FirstOrDefault(i => i.UsagePage == 0x0A && i.Usage == 0 && i.InputLen > 0);
            if (inf is not null)
            {
                var ih = Native.CreateFileW(inf.Path, 0xC0000000, 3, 0, 3, 0x40000000, 0); // overlapped
                if (!ih.IsInvalid) input = new FileStream(ih, FileAccess.Read, 0, isAsync: true);
                else ih.Dispose();
            }
            var dev = new MouseDevice(pid == Protocol.PidDongle, fh, feat.FeatureLen, input);
            if (input is not null) _ = dev.ReadLoop(inf!.InputLen);
            return dev;
        }
        return null;
    }

    async Task ReadLoop(int len)
    {
        var buf = new byte[len];
        try
        {
            while (!stop.IsCancellationRequested)
            {
                int n = await input!.ReadAsync(buf, stop.Token);
                if (n >= 5 && buf[0] == 0x03)
                    Event?.Invoke(buf[1] | buf[2] << 8, buf[3] | buf[4] << 8);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { if (!stop.IsCancellationRequested) Lost?.Invoke(); }
    }

    public bool SetFeature(byte[] packet)
    {
        if (Native.HidD_SetFeature(feature, packet, packet.Length)) return true;
        if (featureLen <= packet.Length) return false;
        var padded = new byte[featureLen]; // some stacks want the full declared report length
        packet.CopyTo(padded, 0);
        return Native.HidD_SetFeature(feature, padded, padded.Length);
    }

    public void Dispose()
    {
        stop.Cancel();
        input?.Dispose();
        feature.Dispose();
    }
}
