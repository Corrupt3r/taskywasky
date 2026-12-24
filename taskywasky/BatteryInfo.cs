using System;
using System.Runtime.InteropServices;
using Windows.Devices.Power;

namespace taskywasky
{
    static class BatteryInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PowerStatus
        {
            public byte AcLine;
            public byte BatteryFlag;
            public byte Percent;
            public byte SystemFlag;
            public uint LifeTime;
            public uint FullLifeTime;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SpDeviceInterfaceData
        {
            public uint cbSize;
            public Guid InterfaceClassGuid;
            public uint Flags;
            public UIntPtr Reserved;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemPowerStatus(out PowerStatus status);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string enumerator, IntPtr hwnd, uint flags);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid interfaceClass,
                                                       uint index, ref SpDeviceInterfaceData data);

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr devInfo, ref SpDeviceInterfaceData data,
                                                            IntPtr detail, uint size, out uint required, IntPtr devInfoData);

        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security,
                                         uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool DeviceIoControl(IntPtr h, uint code, byte[] inBuf, uint inSize,
                                           byte[] outBuf, uint outSize, out uint returned, IntPtr overlapped);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        static readonly IntPtr InvalidHandle = new IntPtr(-1);
        static readonly Guid BatteryClass = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");

        const uint IoctlBatteryQueryTag = 0x294040;
        const uint IoctlBatteryQueryStatus = 0x29404C;

        // Cheap read: charge percent, plugged in or not, battery present or not.
        public static bool ReadQuick(out double percent, out bool pluggedIn, out bool present)
        {
            percent = 0; pluggedIn = false; present = false;
            PowerStatus s;
            if (!GetSystemPowerStatus(out s)) return false;
            present = (s.BatteryFlag & 128) == 0 && s.BatteryFlag != 255;
            pluggedIn = s.AcLine == 1;
            percent = s.Percent <= 100 ? s.Percent : 0;
            return true;
        }

        public sealed class Detail
        {
            public double? RemainingMwh;
            public double? FullMwh;
            public double? DesignMwh;
            public double? RateMw;     // discharge rate in mW, only set while discharging
        }

        public static Detail ReadDetail()
        {
            Detail d = new Detail();
            try
            {
                BatteryReport r = Windows.Devices.Power.Battery.AggregateBattery.GetReport();
                if (r.RemainingCapacityInMilliwattHours.HasValue) d.RemainingMwh = r.RemainingCapacityInMilliwattHours.Value;
                if (r.FullChargeCapacityInMilliwattHours.HasValue) d.FullMwh = r.FullChargeCapacityInMilliwattHours.Value;
                if (r.DesignCapacityInMilliwattHours.HasValue) d.DesignMwh = r.DesignCapacityInMilliwattHours.Value;
                if (r.ChargeRateInMilliwatts.HasValue &&
                    r.Status == Windows.System.Power.BatteryStatus.Discharging)
                    d.RateMw = Math.Abs((double)r.ChargeRateInMilliwatts.Value);
            }
            catch { }
            return d;
        }

        // The battery's present voltage in millivolts (NaN if it can't be read).
        public static double ReadVoltageMv()
        {
            IntPtr devs = IntPtr.Zero;
            try
            {
                Guid g = BatteryClass;
                devs = SetupDiGetClassDevsW(ref g, null, IntPtr.Zero, 0x12); // present + device interfaces
                if (devs == IntPtr.Zero || devs == InvalidHandle) return double.NaN;

                for (uint i = 0; i < 8; i++)
                {
                    SpDeviceInterfaceData did = new SpDeviceInterfaceData();
                    did.cbSize = (uint)Marshal.SizeOf(typeof(SpDeviceInterfaceData));
                    if (!SetupDiEnumDeviceInterfaces(devs, IntPtr.Zero, ref g, i, ref did)) break;

                    uint need;
                    SetupDiGetDeviceInterfaceDetailW(devs, ref did, IntPtr.Zero, 0, out need, IntPtr.Zero);
                    if (need == 0) continue;

                    IntPtr buf = Marshal.AllocHGlobal((int)need);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetailW(devs, ref did, buf, need, out need, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(IntPtr.Add(buf, 4));
                        double mv = QueryVoltage(path);
                        if (!double.IsNaN(mv)) return mv;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            catch { }
            finally
            {
                if (devs != IntPtr.Zero && devs != InvalidHandle) SetupDiDestroyDeviceInfoList(devs);
            }
            return double.NaN;
        }

        static double QueryVoltage(string path)
        {
            IntPtr h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h == InvalidHandle || h == IntPtr.Zero) return double.NaN;
            try
            {
                uint ret;
                byte[] tagIn = new byte[4];
                byte[] tagOut = new byte[4];
                if (!DeviceIoControl(h, IoctlBatteryQueryTag, tagIn, 4, tagOut, 4, out ret, IntPtr.Zero))
                    return double.NaN;
                uint tag = BitConverter.ToUInt32(tagOut, 0);
                if (tag == 0) return double.NaN;

                byte[] wait = new byte[20];                  // BATTERY_WAIT_STATUS: tag, timeout 0, rest 0
                BitConverter.GetBytes(tag).CopyTo(wait, 0);
                byte[] status = new byte[16];                // BATTERY_STATUS: state, capacity, voltage, rate
                if (!DeviceIoControl(h, IoctlBatteryQueryStatus, wait, 20, status, 16, out ret, IntPtr.Zero))
                    return double.NaN;

                uint mv = BitConverter.ToUInt32(status, 8);
                if (mv == 0 || mv == 0xFFFFFFFF) return double.NaN;
                return mv;
            }
            finally { CloseHandle(h); }
        }
    }
}