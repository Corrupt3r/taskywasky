using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace taskywasky
{
    // Reads "\Thermal Zone Information(*)\High Precision Temperature" through the Windows
    // performance counter API (PDH). Values are tenths of Kelvin.
    static class Thermal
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
        static IntPtr counter = IntPtr.Zero;
        static bool initDone;
        static string initError = "";

        static bool Init()
        {
            if (initDone) return initError.Length == 0;
            initDone = true;

            uint r = PdhOpenQueryW(null, IntPtr.Zero, out query);
            if (r != 0) { initError = "PdhOpenQuery 0x" + r.ToString("X"); return false; }

            r = PdhAddEnglishCounterW(query,
                @"\Thermal Zone Information(*)\High Precision Temperature", IntPtr.Zero, out counter);
            if (r != 0) { initError = "PdhAddCounter 0x" + r.ToString("X"); return false; }

            return true;
        }

        // zones = name (like "TZ01") -> temperature in degrees C, junk channels removed.
        public static bool TryRead(out List<KeyValuePair<string, double>> zones, out string error)
        {
            zones = new List<KeyValuePair<string, double>>();
            error = "";

            if (!Init()) { error = initError; return false; }

            uint r = PdhCollectQueryData(query);
            if (r != 0) { error = "PdhCollect 0x" + r.ToString("X"); return false; }

            uint size = 0, count = 0;
            r = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out count, IntPtr.Zero);
            if (r != PDH_MORE_DATA) { error = "PdhGetArray(size) 0x" + r.ToString("X"); return false; }

            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                r = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref size, out count, buf);
                if (r != 0) { error = "PdhGetArray 0x" + r.ToString("X"); return false; }

                const int stride = 24; // pointer(8) + status(4) + padding(4) + double(8)
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = IntPtr.Add(buf, i * stride);
                    IntPtr namePtr = Marshal.ReadIntPtr(item, 0);
                    string name = Marshal.PtrToStringUni(namePtr);
                    int status = Marshal.ReadInt32(item, 8);
                    double raw = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
                    if (name == null || status > 1) continue;

                    // Short name: "\_SB.TZ01" -> "TZ01"
                    int dot = name.LastIndexOf('.');
                    string shortName = dot >= 0 ? name.Substring(dot + 1) : name;

                    // Skip the junk ADC channels TZ31..TZ37
                    if (shortName.StartsWith("TZ", StringComparison.OrdinalIgnoreCase))
                    {
                        int n;
                        if (int.TryParse(shortName.Substring(2), out n) && n >= 31 && n <= 37) continue;
                    }

                    double c = raw / 10.0 - 273.15;
                    if (c < 0 || c > 130) continue;
                    zones.Add(new KeyValuePair<string, double>(shortName, c));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }

            zones.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.Ordinal));
            return true;
        }
    }
}