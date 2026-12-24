using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace taskywasky
{
    // Memory details shown on the Memory page.
    static class MemInfo
    {
        // ---------- Hardware info (read once per app launch) ----------
        public static volatile bool HardwareReady;
        public static double InstalledBytes;      // physically installed RAM
        public static int SpeedMts;               // memory speed in MT/s
        public static string TypeName = "";       // e.g. LPDDR5X
        public static string FormFactor = "";
        public static int SlotsUsed, SlotsTotal;

        // ---------- Live info (read about once per second) ----------
        public sealed class Snapshot
        {
            public double CachedBytes = double.NaN;      // standby + modified pages
            public double PagedPoolBytes = double.NaN;
            public double NonPagedPoolBytes = double.NaN;
            public double CompressedBytes = double.NaN;  // "Memory Compression" process size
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
        static extern uint GetSystemFirmwareTable(uint signature, uint tableId, byte[] buffer, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKb);

        [StructLayout(LayoutKind.Sequential)]
        struct ProcMem
        {
            public uint cb, PageFaultCount;
            public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage,
                           QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
        static extern bool GetProcessMemoryInfo(IntPtr process, out ProcMem counters, uint size);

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
        static IntPtr[] pdhCounters = new IntPtr[0];
        static int compressionPid;   // process id of "Memory Compression" once it has been found (0 = not yet)

        // ---------------- Hardware (SMBIOS) ----------------

        public static void ReadHardware()
        {
            try
            {
                ulong kb;
                if (GetPhysicallyInstalledSystemMemory(out kb)) InstalledBytes = kb * 1024.0;

                const uint Rsmb = 0x52534D42; // 'RSMB'
                uint size = GetSystemFirmwareTable(Rsmb, 0, null, 0);
                if (size >= 8)
                {
                    byte[] buf = new byte[size];
                    if (GetSystemFirmwareTable(Rsmb, 0, buf, size) > 0) ParseSmbios(buf);
                }
            }
            catch { }
            finally { HardwareReady = true; }
        }

        static void ParseSmbios(byte[] buf)
        {
            int tableLen = BitConverter.ToInt32(buf, 4);
            int pos = 8;
            int end = Math.Min(buf.Length, 8 + tableLen);

            ulong sum = 0;
            int total = 0, used = 0, type = 0, ff = 0, speed = 0, cfg = 0;

            while (pos + 4 <= end)
            {
                int t = buf[pos];
                int len = buf[pos + 1];
                if (len < 4 || t == 127) break;

                if (t == 17 && len >= 0x15)
                {
                    total++;
                    int sizeField = BitConverter.ToUInt16(buf, pos + 0x0C);
                    ulong bytes = 0;
                    if (sizeField == 0 || sizeField == 0xFFFF) bytes = 0;
                    else if (sizeField == 0x7FFF)
                    {
                        if (len >= 0x20) bytes = (ulong)(BitConverter.ToUInt32(buf, pos + 0x1C) & 0x7FFFFFFF) * 1048576UL;
                    }
                    else if ((sizeField & 0x8000) != 0) bytes = (ulong)(sizeField & 0x7FFF) * 1024UL;
                    else bytes = (ulong)sizeField * 1048576UL;

                    if (bytes > 0)
                    {
                        used++;
                        sum += bytes;
                        if (used == 1)
                        {
                            if (len >= 0x0F) ff = buf[pos + 0x0E];
                            if (len >= 0x13) type = buf[pos + 0x12];
                            if (len >= 0x17) speed = BitConverter.ToUInt16(buf, pos + 0x15);
                            if (len >= 0x22) cfg = BitConverter.ToUInt16(buf, pos + 0x20);
                        }
                    }
                }

                // skip the text strings that follow the structure (end with two zero bytes)
                int p = pos + len;
                while (p + 1 < end && !(buf[p] == 0 && buf[p + 1] == 0)) p++;
                pos = p + 2;
            }

            SlotsTotal = total;
            SlotsUsed = used;
            if (InstalledBytes <= 0) InstalledBytes = sum;

            int mts = (cfg != 0 && cfg != 0xFFFF) ? cfg : ((speed != 0 && speed != 0xFFFF) ? speed : 0);
            SpeedMts = mts;
            FormFactor = FormFactorName(ff);

            string name = TypeNameOf(type);
            // Real LPDDR5 tops out at 6400 MT/s; anything faster is LPDDR5X.
            if (type == 0x23 && mts > 6400) name = "LPDDR5X";
            TypeName = name;
        }

        static string TypeNameOf(int t)
        {
            switch (t)
            {
                case 0x12: return "DDR";
                case 0x13: return "DDR2";
                case 0x18: return "DDR3";
                case 0x1A: return "DDR4";
                case 0x1B: return "LPDDR";
                case 0x1C: return "LPDDR2";
                case 0x1D: return "LPDDR3";
                case 0x1E: return "LPDDR4";
                case 0x22: return "DDR5";
                case 0x23: return "LPDDR5";
                default: return "";
            }
        }

        static string FormFactorName(int f)
        {
            switch (f)
            {
                case 0x09: return "DIMM";
                case 0x0A: return "TSOP";
                case 0x0B: return "Row of chips";
                case 0x0D: return "SODIMM";
                case 0x0F: return "FB-DIMM";
                case 0x10: return "Die";
                default: return "";
            }
        }

        // ---------------- Live values ----------------

        static void InitPdh()
        {
            try
            {
                string[] paths =
                {
                    @"\Memory\Standby Cache Core Bytes",
                    @"\Memory\Standby Cache Normal Priority Bytes",
                    @"\Memory\Standby Cache Reserve Bytes",
                    @"\Memory\Modified Page List Bytes"
                };

                IntPtr q;
                if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) return;

                IntPtr[] cs = new IntPtr[paths.Length];
                for (int i = 0; i < paths.Length; i++)
                {
                    IntPtr c;
                    if (PdhAddEnglishCounterW(q, paths[i], IntPtr.Zero, out c) != 0)
                    {
                        PdhCloseQuery(q);
                        return;
                    }
                    cs[i] = c;
                }
                pdhQuery = q;
                pdhCounters = cs;
            }
            catch { }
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
                    double page = (double)(ulong)pi.PageSize;
                    s.PagedPoolBytes = (double)(ulong)pi.KernelPaged * page;
                    s.NonPagedPoolBytes = (double)(ulong)pi.KernelNonpaged * page;
                }
            }
            catch { }

            try
            {
                if (!pdhTried) { pdhTried = true; InitPdh(); }
                if (pdhQuery != IntPtr.Zero && PdhCollectQueryData(pdhQuery) == 0)
                {
                    double sum = 0;
                    bool ok = true;
                    foreach (IntPtr c in pdhCounters)
                    {
                        uint t;
                        PdhValue v;
                        if (PdhGetFormattedCounterValue(c, 0x200, out t, out v) == 0 && v.Status == 0) sum += v.Value;
                        else ok = false;
                    }
                    if (ok) s.CachedBytes = sum;
                }
            }
            catch { }

            try
            {
                s.CompressedBytes = ReadCompressed();
            }
            catch { }

            return s;
        }

        // Working set of one process by id, or NaN if it can't be read.
        static double WorkingSetOf(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (h == IntPtr.Zero) return double.NaN;
            try
            {
                uint sz = (uint)Marshal.SizeOf(typeof(ProcMem));
                ProcMem pm;
                if (!GetProcessMemoryInfo(h, out pm, sz)) return double.NaN;
                return (double)(ulong)pm.WorkingSetSize;
            }
            finally { CloseHandle(h); }
        }

        // Size of the "Memory Compression" process. Once its id is known, reading it is one cheap call.
        // The old method (list every process, find it by name) is only used to find the id, or as a fallback.
        static double ReadCompressed()
        {
            if (compressionPid != 0)
            {
                double v = WorkingSetOf(compressionPid);
                if (!double.IsNaN(v)) return v;
                compressionPid = 0;
            }

            Process[] ps = Process.GetProcessesByName("Memory Compression");
            try
            {
                if (ps.Length > 0)
                {
                    double ws = ps[0].WorkingSet64;
                    int id = ps[0].Id;
                    if (!double.IsNaN(WorkingSetOf(id))) compressionPid = id;
                    return ws;
                }
            }
            finally
            {
                foreach (Process p in ps) p.Dispose();
            }
            return double.NaN;
        }
    }
}