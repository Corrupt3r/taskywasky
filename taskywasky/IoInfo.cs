using System;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace taskywasky
{
    // Disk activity (performance counters) and Wi-Fi throughput (network adapter statistics).
    static class IoInfo
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PdhValue { public uint Status; public double Value; }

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

        // ---------------- Disk ----------------

        static bool diskTried;
        static string diskInitError = "";
        static IntPtr diskQuery = IntPtr.Zero;
        static IntPtr idleCounter, readCounter, writeCounter;

        static void InitDisk()
        {
            try
            {
                IntPtr q;
                if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) { diskInitError = "PDH open failed"; return; }

                IntPtr a, b, c;
                uint r1 = PdhAddEnglishCounterW(q, @"\PhysicalDisk(_Total)\% Idle Time", IntPtr.Zero, out a);
                uint r2 = PdhAddEnglishCounterW(q, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", IntPtr.Zero, out b);
                uint r3 = PdhAddEnglishCounterW(q, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", IntPtr.Zero, out c);
                if (r1 != 0 || r2 != 0 || r3 != 0)
                {
                    PdhCloseQuery(q);
                    diskInitError = "Disk counters not found";
                    return;
                }
                idleCounter = a; readCounter = b; writeCounter = c;
                diskQuery = q;
            }
            catch (Exception ex) { diskInitError = ex.Message; }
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

        // Returns false with an empty error while the first sample is still being gathered.
        public static bool TryReadDisk(out double activePct, out double readBps, out double writeBps, out string error)
        {
            activePct = 0; readBps = 0; writeBps = 0; error = "";
            try
            {
                if (!diskTried) { diskTried = true; InitDisk(); }
                if (diskQuery == IntPtr.Zero) { error = diskInitError; return false; }

                uint rc = PdhCollectQueryData(diskQuery);
                if (rc != 0) { error = "Disk counter read failed (0x" + rc.ToString("X") + ")"; return false; }

                double idle, rd, wr;
                if (!Fmt(idleCounter, out idle) || !Fmt(readCounter, out rd) || !Fmt(writeCounter, out wr))
                    return false;

                double active = 100.0 - idle;
                if (active < 0) active = 0;
                if (active > 100) active = 100;
                activePct = active;
                readBps = rd;
                writeBps = wr;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ---------------- Wi-Fi ----------------

        static readonly Stopwatch sw = Stopwatch.StartNew();
        static NetworkInterface wifiNic;
        static string wifiId = "";
        static long lastEnumMs = -100000;
        static bool havePrev;
        static long prevRx, prevTx, prevMs;

        static void FindWifi(long now)
        {
            lastEnumMs = now;
            NetworkInterface best = null;
            foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                if (best == null ||
                    (n.OperationalStatus == OperationalStatus.Up && best.OperationalStatus != OperationalStatus.Up))
                    best = n;
            }
            wifiNic = best;
            string id = best == null ? "" : best.Id;
            if (id != wifiId) { wifiId = id; havePrev = false; }
        }

        // First call returns zeros (it needs two readings to get a rate).
        public static bool TryReadWifi(out double sendBps, out double recvBps, out double linkBps,
                                       out string name, out string error)
        {
            sendBps = 0; recvBps = 0; linkBps = 0; name = ""; error = "";
            try
            {
                long now = sw.ElapsedMilliseconds;
                if (wifiNic == null || now - lastEnumMs > 10000) FindWifi(now);
                if (wifiNic == null) { error = "No Wi-Fi adapter found"; havePrev = false; return false; }

                name = wifiNic.Description;
                try { linkBps = wifiNic.Speed; } catch { linkBps = 0; }
                if (linkBps < 0) linkBps = 0;

                IPInterfaceStatistics st = wifiNic.GetIPStatistics();
                long rx = st.BytesReceived, tx = st.BytesSent;

                if (havePrev && now > prevMs)
                {
                    double dt = (now - prevMs) / 1000.0;
                    sendBps = Math.Max(0, (tx - prevTx) * 8.0 / dt);
                    recvBps = Math.Max(0, (rx - prevRx) * 8.0 / dt);
                }
                prevRx = rx; prevTx = tx; prevMs = now; havePrev = true;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                havePrev = false;
                wifiNic = null;
                return false;
            }
        }
    }
}