using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace taskywasky
{
    // Reads GPU utilization and memory from the Windows performance counters (PDH).
    static class Gpu
    {
        const uint PDH_FMT_DOUBLE = 0x00000200;
        const uint PDH_MORE_DATA = 0x800007D2;

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQueryW(string source, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format,
            ref uint bufferSize, out uint itemCount, IntPtr buffer);

        static IntPtr query = IntPtr.Zero;
        static IntPtr engineCounter = IntPtr.Zero;
        static IntPtr dedicatedCounter = IntPtr.Zero;
        static IntPtr sharedCounter = IntPtr.Zero;
        static bool initDone;
        static string initError = "";

        // Reused between reads so a read does not allocate a new native buffer and new collections every time.
        static IntPtr buffer = IntPtr.Zero;
        static uint bufferSize;
        static readonly List<KeyValuePair<string, double>> engines = new List<KeyValuePair<string, double>>();
        static readonly List<KeyValuePair<string, double>> scratch = new List<KeyValuePair<string, double>>();
        static readonly Dictionary<string, double> sums = new Dictionary<string, double>();
        static readonly Dictionary<string, string> types = new Dictionary<string, string>();

        static bool Init()
        {
            if (initDone) return initError.Length == 0;
            initDone = true;

            uint r = PdhOpenQueryW(null, IntPtr.Zero, out query);
            if (r != 0) { initError = "PdhOpenQuery 0x" + r.ToString("X"); return false; }

            r = PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out engineCounter);
            if (r != 0) { initError = "GPU Engine counter 0x" + r.ToString("X"); return false; }

            // Memory counters are optional.
            if (PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out dedicatedCounter) != 0)
                dedicatedCounter = IntPtr.Zero;
            if (PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out sharedCounter) != 0)
                sharedCounter = IntPtr.Zero;

            return true;
        }

        static bool ReadArray(IntPtr counter, List<KeyValuePair<string, double>> items, out string error)
        {
            error = "";
            items.Clear();
            uint count = 0, r = 0;
            string label = "PdhGetArray 0x";

            // Normally one call (the buffer from the last read is big enough). If Windows says it needs more
            // room, grow the buffer (with some slack) and ask again.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                if (buffer == IntPtr.Zero) label = "PdhGetArray(size) 0x";
                uint size = bufferSize;
                r = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out count, buffer);
                if (r == 0) break;
                if (r != PDH_MORE_DATA) { error = label + r.ToString("X"); return false; }

                uint want = size + size / 4 + 1024;
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                buffer = Marshal.AllocHGlobal((int)want);
                bufferSize = want;
                label = "PdhGetArray 0x";
            }
            if (r != 0) { error = label + r.ToString("X"); return false; }

            const int stride = 24; // pointer(8) + status(4) + padding(4) + double(8)
            for (int i = 0; i < count; i++)
            {
                IntPtr item = IntPtr.Add(buffer, i * stride);
                IntPtr namePtr = Marshal.ReadIntPtr(item, 0);
                string name = Marshal.PtrToStringUni(namePtr);
                int status = Marshal.ReadInt32(item, 8);
                double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                if (name == null || status > 1) continue;
                items.Add(new KeyValuePair<string, double>(name, value));
            }
            return true;
        }

        // utilPct: like Task Manager, the busiest single engine (3D, Compute, Copy, Video...), summed over processes.
        public static bool TryRead(out double utilPct, out string engineType,
                                   out double dedicatedGb, out double sharedGb, out string error)
        {
            utilPct = 0; engineType = ""; dedicatedGb = 0; sharedGb = 0; error = "";

            if (!Init()) { error = initError; return false; }

            uint r = PdhCollectQueryData(query);
            if (r != 0) { error = "PdhCollect 0x" + r.ToString("X"); return false; }

            if (!ReadArray(engineCounter, engines, out error)) return false;

            sums.Clear();
            types.Clear();
            foreach (KeyValuePair<string, double> e in engines)
            {
                // "pid_123_luid_0x..._phys_0_eng_0_engtype_3D" -> group key without the process id
                int i = e.Key.IndexOf("_luid_", StringComparison.Ordinal);
                string key = i >= 0 ? e.Key.Substring(i) : e.Key;
                double cur;
                sums.TryGetValue(key, out cur);
                sums[key] = cur + e.Value;

                if (!types.ContainsKey(key))
                {
                    int t = e.Key.LastIndexOf("_engtype_", StringComparison.Ordinal);
                    types[key] = t >= 0 ? e.Key.Substring(t + 9) : "";
                }
            }

            double best = 0;
            string bestType = "";
            foreach (KeyValuePair<string, double> g in sums)
            {
                if (g.Value > best) { best = g.Value; bestType = types[g.Key]; }
            }
            if (best > 100) best = 100;
            utilPct = best;
            engineType = bestType;

            double gb = 1024.0 * 1024.0 * 1024.0;
            string ignore;
            if (dedicatedCounter != IntPtr.Zero)
            {
                if (ReadArray(dedicatedCounter, scratch, out ignore))
                    foreach (KeyValuePair<string, double> x in scratch) dedicatedGb += x.Value / gb;
            }
            if (sharedCounter != IntPtr.Zero)
            {
                if (ReadArray(sharedCounter, scratch, out ignore))
                    foreach (KeyValuePair<string, double> x in scratch) sharedGb += x.Value / gb;
            }

            return true;
        }
    }
}