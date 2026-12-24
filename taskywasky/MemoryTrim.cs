using System;
using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading;

namespace taskywasky
{
    // Gives memory back to Windows every minute and shortly after heavy moments (tab switches, battery load): collects the .NET heap (and squeezes it together),
    // then tells Windows it may take back the pages the app is not using right now.
    // The app's own working set grows back only with what it really touches.
    static class MemoryTrim
    {
        [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSizeEx(IntPtr process, IntPtr min, IntPtr max, uint flags);

        static Timer timer;
        static readonly Timer soon = new Timer(_ => Trim(), null, Timeout.Infinite, Timeout.Infinite);
        static readonly object gate = new object();

        public static void Start()
        {
            if (timer != null) return;
            timer = new Timer(_ => Trim(), null, 4000, 60000);   // first time after 4 s, then every minute
        }

        // Cleans up a couple of seconds from now. Calling it again before then just restarts the wait,
        // so a burst of tab switches causes one cleanup after the last one.
        public static void TrimSoon()
        {
            soon.Change(2500, Timeout.Infinite);
        }

        static void Trim()
        {
            lock (gate)   // never two cleanups at once
                try
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(2, GCCollectionMode.Forced, true, true);
                    GC.WaitForPendingFinalizers();
                    using (Process me = Process.GetCurrentProcess())
                        SetProcessWorkingSetSizeEx(me.Handle, (IntPtr)(-1), (IntPtr)(-1), 0);
                }
                catch { }
        }
    }
}