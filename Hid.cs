using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SleepLights
{
    internal sealed class Endpoint
    {
        internal string Path;
        internal ushort Vid, Pid, Page, Usage, Output, Input, Feature;
        internal bool Mic { get { return Vid == 0x3142 && Pid == 0x01a8 && Page == 0xff00 && Usage == 0x55aa && Output == 257 && Input == 257 &&
                                            Path!=null && Path.IndexOf("&mi_04",StringComparison.OrdinalIgnoreCase)>=0; } }
        internal bool Arm { get { return Vid==0x3142 && Pid==0x0038 && Page==0x00ff && Usage==1 && Output==65 &&
                                            Path!=null && Path.IndexOf("&mi_00",StringComparison.OrdinalIgnoreCase)>=0; } }
        public override string ToString()
        {
            return String.Format("{0:X4}:{1:X4} usage={2:X4}:{3:X4} input={4} output={5} feature={6}", Vid, Pid, Page, Usage, Input, Output, Feature);
        }
    }

    internal static class Hid
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Interface
        {
            public int Size;
            public Guid Guid;
            public int Flags;
            public IntPtr Reserved;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Attributes { public int Size; public ushort Vendor, Product, Version; }
        [StructLayout(LayoutKind.Sequential, Size=64)]
        struct Caps { public ushort Usage, Page, Input, Output, Feature; }

        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
        [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attributes a);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr data);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr data);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr data, out Caps caps);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern IntPtr SetupDiGetClassDevs(ref Guid guid, string enumerator, IntPtr parent, uint flags);
        [DllImport("setupapi.dll", SetLastError=true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr info, IntPtr device, ref Guid guid, uint index, ref Interface entry);
        [DllImport("setupapi.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr info, ref Interface entry, IntPtr detail, uint size, out uint required, IntPtr device);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr info);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
        static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        static Endpoint Identify(SafeFileHandle h, string path)
        {
            var a = new Attributes { Size=Marshal.SizeOf(typeof(Attributes)) };
            if (h.IsInvalid || !HidD_GetAttributes(h, ref a) || a.Vendor != 0x3142 ||
                (a.Product != 0x01a8 && a.Product != 0x0038)) return null;
            IntPtr data;
            if (!HidD_GetPreparsedData(h, out data)) return null;
            try {
                Caps caps;
                if (HidP_GetCaps(data, out caps) != 0x110000) return null;
                return new Endpoint { Path=path, Vid=a.Vendor, Pid=a.Product, Page=caps.Page, Usage=caps.Usage,
                                      Output=caps.Output, Input=caps.Input, Feature=caps.Feature };
            } finally { HidD_FreePreparsedData(data); }
        }
        internal static List<Endpoint> List()
        {
            var result = new List<Endpoint>();
            Guid guid;
            HidD_GetHidGuid(out guid);
            IntPtr info = SetupDiGetClassDevs(ref guid, null, IntPtr.Zero, 0x12);
            if (info == new IntPtr(-1)) return result;
            try {
                var item = new Interface { Size = Marshal.SizeOf(typeof(Interface)) };
                for (uint i=0; SetupDiEnumDeviceInterfaces(info, IntPtr.Zero, ref guid, i, ref item); i++) {
                    uint bytes;
                    SetupDiGetDeviceInterfaceDetail(info, ref item, IntPtr.Zero, 0, out bytes, IntPtr.Zero);
                    if (bytes < 8 || bytes > 65536) continue;
                    IntPtr detail = Marshal.AllocHGlobal((int)bytes);
                    try {
                        Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(info, ref item, detail, bytes, out bytes, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                        if (path.IndexOf("vid_3142&pid_",StringComparison.OrdinalIgnoreCase)<0) continue;
                        using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
                            Endpoint ep = Identify(h, path);
                            if (ep != null) result.Add(ep);
                        }
                    } finally { Marshal.FreeHGlobal(detail); }
                }
            } finally { SetupDiDestroyDeviceInfoList(info); }
            return result;
        }
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool WriteFile(SafeFileHandle h, IntPtr data, int length, IntPtr written, IntPtr overlapped);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr overlapped, out uint size, bool wait);
        [DllImport("kernel32.dll", SetLastError=true)]
        static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);

        [DllImport("hid.dll", SetLastError=true)]
        static extern bool HidD_GetInputReport(SafeFileHandle h,[In,Out] byte[] bytes,int count);
        [DllImport("hid.dll", SetLastError=true)]
        static extern bool HidD_SetOutputReport(SafeFileHandle h,byte[] bytes,int count);

        // BM38 goes through the interrupt endpoint, AM8 Pro uses control transfers.
        static void Send(SafeFileHandle h, byte[] report)
        {
            using (var done = new System.Threading.ManualResetEvent(false)) {
                IntPtr ov = Marshal.AllocHGlobal(3*IntPtr.Size + 8);
                IntPtr data = Marshal.AllocHGlobal(report.Length);
                try {
                    Marshal.Copy(report,0,data,report.Length);
                    Marshal.Copy(new byte[3*IntPtr.Size + 8],0,ov,3*IntPtr.Size + 8);
                    Marshal.WriteIntPtr(ov,2*IntPtr.Size+8,done.SafeWaitHandle.DangerousGetHandle());
                    if (!WriteFile(h,data,report.Length,IntPtr.Zero,ov)) {
                        int error = Marshal.GetLastWin32Error();
                        if (error != 997) throw new System.ComponentModel.Win32Exception(error);
                        if (!done.WaitOne(120)) CancelIoEx(h, ov);
                    }
                    uint written;
                    if (!GetOverlappedResult(h,ov,out written,true))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    if (written != report.Length) throw new System.IO.IOException("Short HID report");
                } finally {
                    Marshal.FreeHGlobal(data);
                    Marshal.FreeHGlobal(ov);
                    GC.KeepAlive(done);
                }
            }
        }
        internal static void Write(Endpoint ep, bool on)
        {
            using (var handle = CreateFile(ep.Path,ep.Mic ? 0xc0000000u : 0x40000000u,3,IntPtr.Zero,3,ep.Mic ? 0u : 0x40000000u,IntPtr.Zero)) {
                if (handle.IsInvalid) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                var now = Identify(handle, ep.Path);
                if (now == null || (!now.Mic && !now.Arm) || now.Pid != ep.Pid || now.Page != ep.Page)
                    throw new InvalidOperationException("Unsupported HID interface");
                var report = SwitchReport(now,on);
                if (now.Mic) {
                    if (!HidD_SetOutputReport(handle, report, report.Length))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                } else Send(handle,report);
            }
        }
        internal static byte[] SwitchReport(Endpoint ep,bool on)
        {
            if(!ep.Mic && !ep.Arm) throw new InvalidOperationException("Unsupported lighting device");
            var data=new byte[ep.Output];
            byte[] frame = { 0,0xA5,0x5A,0xFE,2,0x11,(byte)(on ? 1 : 0),0x16 };
            Buffer.BlockCopy(frame,0,data,0,frame.Length);
            return data;
        }
        // AM8 Pro readback. The first byte is the Windows HID report ID.
        public static bool? QueryMic(Endpoint ep)
        {
            if (ep==null || !ep.Mic || ep.Input!=257) return null;
            using (var h = CreateFile(ep.Path,0xc0000000,3,IntPtr.Zero,3,0,IntPtr.Zero)) {
                if (h.IsInvalid) return null;
                var now=Identify(h,ep.Path);
                if (now==null || !now.Mic || now.Input!=257) return null;
                byte[] query=new byte[257];
                byte[] prefix={0,0xA5,0x5A,0xFE,0,0x16};
                Array.Copy(prefix,query,prefix.Length);
                if(!HidD_SetOutputReport(h,query,query.Length)) return null;
                for(int i=0;i<2;i++) {
                    System.Threading.Thread.Sleep(20);
                    byte[] data=new byte[257];
                    if(!HidD_GetInputReport(h,data,data.Length)) continue;
                    bool? state=ParseMic(data);
                    if (state.HasValue) return state;
                }
                return null;
            }
        }
        internal static bool? ParseMic(byte[] data)
        {
            if (data.Length!=257 || data[0]!=0 || data[1]!=0xA5 || data[2]!=0x5A || data[3]!=0xFE || data[4]==0) return null;
            int pos=1+117+(data[1+15]==12?36:0);
            if(data[pos]<=1 && data[4]+4>=pos && data[4]+5<data.Length && data[data[4]+5]==0x16)
                return data[pos]!=0;
            return null;
        }
    }
}
