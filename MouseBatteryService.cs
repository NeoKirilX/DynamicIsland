using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DynamicIsland;

static class MouseBatteryService
{
    public const int Unknown = -1;
    const uint DigCfPresent = 0x02;
    const uint DigCfDeviceInterface = 0x10;
    const uint GenericReadWrite = 0xC0000000;
    const uint FileShareReadWrite = 0x03;
    const uint OpenExisting = 0x03;
    const uint FileFlagOverlapped = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr pp);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_FreePreparsedData(IntPtr pp);
    [DllImport("hid.dll", SetLastError = true)] static extern int HidP_GetCaps(IntPtr pp, out HIDP_CAPS caps);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_SetOutputReport(IntPtr h, byte[] buf, int len);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hw, int flags);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Auto)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr dInfo);
    [DllImport("setupapi.dll", SetLastError = true)] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)] static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);

    static readonly object Sync = new();
    static Task<int>? _inflight;

    public static Task<int> ChargeAsync()
    {
        lock (Sync)
        {
            if (_inflight is { IsCompleted: false }) return _inflight;
            return _inflight = Task.Run(ReadBatteryPercent);
        }
    }

    static int ReadBatteryPercent()
    {
        try
        {
            HidD_GetHidGuid(out Guid hidGuid);
            IntPtr infoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, (int)(DigCfPresent | DigCfDeviceInterface));
            if (infoSet == IntPtr.Zero || infoSet == new IntPtr(-1)) return Unknown;

            string? targetPath = null;
            try
            {
                var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                for (int i = 0; SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, ref hidGuid, i, ref ifData); i++)
                {
                    SetupDiGetDeviceInterfaceDetail(infoSet, ref ifData, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                    if (req <= 4) continue;

                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(infoSet, ref ifData, buf, req, out _, IntPtr.Zero)) continue;

                        string? path = Marshal.PtrToStringAuto(IntPtr.Add(buf, 4));
                        if (string.IsNullOrEmpty(path) || path.IndexOf("vid_1ea7", StringComparison.OrdinalIgnoreCase) < 0) continue;

                        using SafeFileHandle probe = CreateFile(path, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
                        if (probe.IsInvalid) continue;
                        if (!HidD_GetPreparsedData(probe.DangerousGetHandle(), out IntPtr pp)) continue;
                        try
                        {
                            HidP_GetCaps(pp, out HIDP_CAPS caps);
                            if (caps.UsagePage == 0xFFB5 && caps.Usage == 0x0001)
                            {
                                targetPath = path;
                                break;
                            }
                        }
                        finally
                        {
                            HidD_FreePreparsedData(pp);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(buf);
                    }
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(infoSet);
            }

            if (targetPath == null) return Unknown;

            using SafeFileHandle h = CreateFile(targetPath, GenericReadWrite, FileShareReadWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
            if (h.IsInvalid) return Unknown;

            using var fs = new FileStream(h, FileAccess.ReadWrite, 64, true);
            byte[] reqBuf = [0xB5, 0x05, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
            if (!HidD_SetOutputReport(h.DangerousGetHandle(), reqBuf, reqBuf.Length))
            {
                fs.Write(reqBuf, 0, reqBuf.Length);
                fs.Flush();
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(2.5);
            byte[] rbuf = new byte[8];
            while (DateTime.UtcNow < deadline)
            {
                IAsyncResult ar = fs.BeginRead(rbuf, 0, 8, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(400)) break;
                int n = fs.EndRead(ar);
                if (n >= 8 && rbuf[0] == 0xB5)
                {
                    int lvl = -1;
                    if (rbuf[1] == 0x05 && rbuf[2] == 0x94) lvl = rbuf[6];
                    else if (rbuf[1] == 0x67) lvl = rbuf[7];
                    if (lvl is >= 1 and <= 100) return lvl;
                }
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
        return Unknown;
    }
}
