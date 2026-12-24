using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace taskywasky
{
    // CPU details shown on the CPU page.
    static class CpuInfo
    {
        // ---------- Read once per app launch ----------
        public static volatile bool StaticReady;
        public static double BaseGhz = double.NaN;
        public static int Sockets, Cores;
        public static double L1Bytes, L2Bytes, L3Bytes;
        public static string Virtualization = "n/a";

        // ---------- Read about once per second ----------
        public sealed class Snapshot
        {
            public int Processes = -1;
            public int Threads = -1;
            public int Handles = -1;
            public double SpeedGhz = double.NaN;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PerfInfo
        {
            public uint cb;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable,
                           SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PdhValue { public uint Status; public double Value; }

        [DllImport("psapi.dll", EntryPoint = "GetPerformanceInfo")]
        static extern bool GetPerformanceInfo(out PerfInfo info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint returnedLength);

        [DllImport("kernel32.dll")]
        static extern bool IsProcessorFeaturePresent(uint feature);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PdhValue value);

        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr query);

        static bool pdhTried;
        static IntPtr pdhQuery = IntPtr.Zero;
        static IntPtr perfCounter, freqCounter;

        public static void ReadStatic()
        {
            try
            {
                // Base speed: the CPU's rated MHz from the registry.
                object v = Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null);
                if (v is int)
                {
                    int mhz = (int)v;
                    if (mhz > 0) BaseGhz = mhz / 1000.0;
                }

                // Sockets, cores and cache sizes.
                uint len = 0;
                GetLogicalProcessorInformationEx(0xFFFF, IntPtr.Zero, ref len);
                if (len > 0)
                {
                    IntPtr buf = Marshal.AllocHGlobal((int)len);
                    try
                    {
                        if (GetLogicalProcessorInformationEx(0xFFFF, buf, ref len))
                        {
                            int off = 0, s = 0, c = 0;
                            double l1 = 0, l2 = 0, l3 = 0;
                            while (off + 16 <= (int)len)
                            {
                                int rel = Marshal.ReadInt32(buf, off);
                                int size = Marshal.ReadInt32(buf, off + 4);
                                if (size <= 0) break;

                                if (rel == 0) c++;            // RelationProcessorCore
                                else if (rel == 3) s++;       // RelationProcessorPackage
                                else if (rel == 2)            // RelationCache
                                {
                                    int level = Marshal.ReadByte(buf, off + 8);
                                    double cacheSize = (uint)Marshal.ReadInt32(buf, off + 12);
                                    if (level == 1) l1 += cacheSize;
                                    else if (level == 2) l2 += cacheSize;
                                    else if (level == 3) l3 += cacheSize;
                                }
                                off += size;
                            }
                            Sockets = s;
                            Cores = c;
                            L1Bytes = l1;
                            L2Bytes = l2;
                            L3Bytes = l3;
                        }
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }

                // 21 = PF_VIRT_FIRMWARE_ENABLED
                Virtualization = IsProcessorFeaturePresent(21) ? "Enabled" : "Disabled";
            }
            catch { }
            finally { StaticReady = true; }
        }

        static void InitPdh()
        {
            try
            {
                IntPtr q;
                if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) return;

                IntPtr a, b;
                uint r1 = PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\% Processor Performance", IntPtr.Zero, out a);
                uint r2 = PdhAddEnglishCounterW(q, @"\Processor Information(_Total)\Processor Frequency", IntPtr.Zero, out b);
                if (r1 != 0 || r2 != 0)
                {
                    PdhCloseQuery(q);
                    return;
                }
                perfCounter = a;
                freqCounter = b;
                pdhQuery = q;
            }
            catch { }
        }

        static bool Fmt(IntPtr counter, out double value)
        {
            uint t;
            PdhValue pv;
            value = 0;
            if (PdhGetFormattedCounterValue(counter, 0x200, out t, out pv) == 0 && (pv.Status == 0 || pv.Status == 1))
            {
                value = pv.Value;
                return true;
            }
            return false;
        }

        public static Snapshot ReadDynamic()
        {
            Snapshot s = new Snapshot();

            try
            {
                uint size = (uint)Marshal.SizeOf(typeof(PerfInfo));
                PerfInfo pi;
                if (GetPerformanceInfo(out pi, size))
                {
                    s.Processes = (int)pi.ProcessCount;
                    s.Threads = (int)pi.ThreadCount;
                    s.Handles = (int)pi.HandleCount;
                }
            }
            catch { }

            try
            {
                if (!pdhTried) { pdhTried = true; InitPdh(); }
                if (pdhQuery != IntPtr.Zero && PdhCollectQueryData(pdhQuery) == 0)
                {
                    double perf, freqMhz;
                    if (Fmt(perfCounter, out perf) && Fmt(freqCounter, out freqMhz))
                        s.SpeedGhz = freqMhz * perf / 100.0 / 1000.0;
                }
            }
            catch { }

            return s;
        }
    }
}