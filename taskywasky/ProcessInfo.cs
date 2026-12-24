using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace taskywasky
{
    // One visible row of the Processes list. Rows are never added/moved/redrawn when values change:
    // every second each row just receives the data of the process that now belongs in its slot.
    public sealed class ProcRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        string key = "", name = "", cpuText = "", memText = "", diskText = "", genericGlyph = "\uE737", chevronGlyph = "\uE76C";
        Brush cpuBrush, memBrush, diskBrush;
        ImageSource icon;
        Visibility genericVis = Visibility.Visible, iconVis = Visibility.Collapsed, chevronVis = Visibility.Collapsed, winVis = Visibility.Collapsed, ecoVis = Visibility.Collapsed;
        Thickness indent = new Thickness(24, 0, 8, 0), chevronMargin = new Thickness(6, 0, 0, 0);

        public string Key { get { return key; } }
        public string Name { get { return name; } }
        public string CpuText { get { return cpuText; } }
        public string MemText { get { return memText; } }
        public string DiskText { get { return diskText; } }
        public Brush CpuBrush { get { return cpuBrush; } }
        public Brush MemBrush { get { return memBrush; } }
        public Brush DiskBrush { get { return diskBrush; } }
        public ImageSource Icon { get { return icon; } }
        public Visibility GenericVis { get { return genericVis; } }
        public Visibility IconVis { get { return iconVis; } }
        public Visibility WinVis { get { return winVis; } }
        public Visibility EcoVis { get { return ecoVis; } }
        public Visibility ChevronVis { get { return chevronVis; } }
        public string ChevronGlyph { get { return chevronGlyph; } }
        public string GenericGlyph { get { return genericGlyph; } }
        public Thickness Indent { get { return indent; } }
        public Thickness ChevronMargin { get { return chevronMargin; } }   // the arrow moves in with its row, so a sub-item's arrow sits at that sub-item

        // Only the values that actually changed raise a notification, so unchanged cells are never touched.
        public void Assign(string k, string n, string cpuT, string memT, string diskT,
                           Brush cb, Brush mb, Brush db, ImageSource ic,
                           int level, bool expandable, bool expanded, string glyph, bool eco)
        {
            if (key != k) { key = k; Raise("Key"); }
            if (name != n) { name = n; Raise("Name"); }
            if (cpuText != cpuT) { cpuText = cpuT; Raise("CpuText"); }
            if (memText != memT) { memText = memT; Raise("MemText"); }
            if (diskText != diskT) { diskText = diskT; Raise("DiskText"); }
            if (!object.ReferenceEquals(cpuBrush, cb)) { cpuBrush = cb; Raise("CpuBrush"); }
            if (!object.ReferenceEquals(memBrush, mb)) { memBrush = mb; Raise("MemBrush"); }
            if (!object.ReferenceEquals(diskBrush, db)) { diskBrush = db; Raise("DiskBrush"); }
            if (!object.ReferenceEquals(icon, ic)) { icon = ic; Raise("Icon"); }
            if (genericGlyph != glyph) { genericGlyph = glyph; Raise("GenericGlyph"); }
            bool win = glyph == "WIN";   // the Windows 11 bundle draws the Start-menu logo
            Visibility gv = (ic == null && !win) ? Visibility.Visible : Visibility.Collapsed;
            Visibility iv = ic == null ? Visibility.Collapsed : Visibility.Visible;
            Visibility wv = (ic == null && win) ? Visibility.Visible : Visibility.Collapsed;
            if (genericVis != gv) { genericVis = gv; Raise("GenericVis"); }
            if (iconVis != iv) { iconVis = iv; Raise("IconVis"); }
            if (winVis != wv) { winVis = wv; Raise("WinVis"); }
            Visibility ev = eco ? Visibility.Visible : Visibility.Collapsed;
            if (ecoVis != ev) { ecoVis = ev; Raise("EcoVis"); }
            Visibility cv = expandable ? Visibility.Visible : Visibility.Collapsed;
            if (chevronVis != cv) { chevronVis = cv; Raise("ChevronVis"); }
            string cg = expanded ? "\uE70D" : "\uE76C";
            if (chevronGlyph != cg) { chevronGlyph = cg; Raise("ChevronGlyph"); }
            Thickness ind = new Thickness(24 + level * 20, 0, 8, 0);
            if (indent.Left != ind.Left) { indent = ind; chevronMargin = new Thickness(6 + level * 20, 0, 0, 0); Raise("Indent"); Raise("ChevronMargin"); }
        }

        void Raise(string p)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(p));
        }
    }

    // Reads every running process with a single NtQuerySystemInformation call (the same source Task Manager uses):
    // name, CPU time, private working set and I/O bytes for ALL processes, no per-process access problems.
    static class ProcInfo
    {
        public sealed class Item
        {
            public uint Pid;
            public string Exe;
            public uint Session;         // 0 = Windows services / system
            public uint Ppid;            // parent process id
            public long Created;         // start time (used to find an app's main process)
            public string Cmd;           // command line (read once; only for programs outside the Windows folder)
            public double CpuPct, DiskBps;   // this process's CPU % and disk bytes/s over the last second (filled in by the page)
            public bool Eco;             // Efficiency mode (EcoQoS) is on
            public string Pkg;           // Microsoft Store package full name ("" if not a Store app)
            public string Path;          // full path of the exe (used to fetch the icon)
            public string App;           // the app this process belongs to (its real name, e.g. "Microsoft Edge")
            public ulong CpuTime100ns;   // kernel + user
            public ulong MemBytes;       // private working set (Task Manager's Memory column)
            public ulong IoBytes;        // read + write transfer bytes so far
        }

        [DllImport("ntdll.dll")]
        static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        const int SystemProcessInformation = 5;
        const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

        static IntPtr buf = IntPtr.Zero;
        static int bufSize = 0;

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackageFullName(IntPtr h, ref uint len, StringBuilder name);
        [StructLayout(LayoutKind.Sequential)] struct PowerThrottle { public uint Version, ControlMask, StateMask; }
        [DllImport("kernel32.dll")] static extern bool GetProcessInformation(IntPtr h, int cls, ref PowerThrottle s, int size);
        [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buf, int len, out int ret);
        static readonly string winDirPath = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        static readonly Dictionary<uint, string> pidCmd = new Dictionary<uint, string>();

        // Command line of a process (tells Edge/WebView2/Electron helper processes apart: --type=gpu-process, renderer...). Read once per process.
        static string CmdOf(uint pid)
        {
            string c;
            if (pidCmd.TryGetValue(pid, out c)) return c;
            c = "";
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h != IntPtr.Zero)
            {
                int size = 2048;
                IntPtr b = Marshal.AllocHGlobal(size);
                try
                {
                    int ret;
                    int st = NtQueryInformationProcess(h, 60, b, size, out ret);   // 60 = ProcessCommandLineInformation
                    if (st == unchecked((int)0xC0000004) || st == unchecked((int)0x80000005))
                    {
                        Marshal.FreeHGlobal(b);
                        size = Math.Max(ret, size) + 64;
                        b = Marshal.AllocHGlobal(size);
                        st = NtQueryInformationProcess(h, 60, b, size, out ret);
                    }
                    if (st >= 0)
                    {
                        int len = (ushort)Marshal.ReadInt16(b, 0);
                        IntPtr sp = Marshal.ReadIntPtr(b, IntPtr.Size == 8 ? 8 : 4);
                        if (len > 0 && sp != IntPtr.Zero) c = Marshal.PtrToStringUni(sp, len / 2);
                    }
                }
                catch { }
                finally { Marshal.FreeHGlobal(b); CloseHandle(h); }
            }
            pidCmd[pid] = c;
            return c;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, uint flags, StringBuilder name, ref int size);

        // Remembered between reads so the file lookups happen once per process / per exe.
        static readonly Dictionary<uint, KeyValuePair<long, string>> pidExe = new Dictionary<uint, KeyValuePair<long, string>>();   // exe name per process (made once, not every second)
        static readonly Dictionary<uint, string> pidPath = new Dictionary<uint, string>();
        static readonly Dictionary<uint, string> pidPkg = new Dictionary<uint, string>();
        static readonly Dictionary<string, string> pathApp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Efficiency mode = the process asked Windows to run it as "EcoQoS". Re-checked every 3 seconds per process.
        static readonly Dictionary<uint, KeyValuePair<long, bool>> pidEco = new Dictionary<uint, KeyValuePair<long, bool>>();

        static bool EcoOf(uint pid)
        {
            long now = Environment.TickCount64;
            KeyValuePair<long, bool> c;
            if (pidEco.TryGetValue(pid, out c) && now - c.Key < 3000) return c.Value;
            bool eco = false;
            IntPtr h = OpenProcess(0x1000 | 0x0400, false, pid);
            if (h != IntPtr.Zero)
            {
                PowerThrottle t = new PowerThrottle();
                t.Version = 1;
                if (GetProcessInformation(h, 4, ref t, Marshal.SizeOf<PowerThrottle>()))   // 4 = ProcessPowerThrottling
                    eco = (t.ControlMask & 1) != 0 && (t.StateMask & 1) != 0;
                CloseHandle(h);
            }
            pidEco[pid] = new KeyValuePair<long, bool>(now, eco);
            return eco;
        }

        static string PathOf(uint pid)
        {
            string p;
            if (pidPath.TryGetValue(pid, out p)) return p;
            p = "";
            IntPtr h = OpenProcess(0x1000, false, pid);     // PROCESS_QUERY_LIMITED_INFORMATION
            if (h != IntPtr.Zero)
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageNameW(h, 0, sb, ref size)) p = sb.ToString();

                StringBuilder pk = new StringBuilder(300);
                uint plen = (uint)pk.Capacity;
                if (GetPackageFullName(h, ref plen, pk) == 0) pidPkg[pid] = pk.ToString();   // Microsoft Store (packaged) app
                CloseHandle(h);
            }
            pidPath[pid] = p;
            return p;
        }

        // The name Windows shows for the program (its file description), falling back to the exe name.
        static string AppNameFor(string path, string exe)
        {
            string fallback = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe;
            if (path.Length == 0) return fallback;
            string name;
            if (pathApp.TryGetValue(path, out name)) return name.Length > 0 ? name : fallback;
            name = "";
            try
            {
                FileVersionInfo vi = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription)) name = vi.FileDescription.Trim();
                else if (!string.IsNullOrWhiteSpace(vi.ProductName)) name = vi.ProductName.Trim();
            }
            catch { }
            // core Windows files all say "Microsoft(R) Windows(R) Operating System": use the exe name instead
            if (name.IndexOf("Operating System", StringComparison.OrdinalIgnoreCase) >= 0) name = "";
            pathApp[path] = name;
            return name.Length > 0 ? name : fallback;
        }

        // Called when the Processes tab is left: gives the big native read buffer back.
        public static void Release()
        {
            lock (typeof(ProcInfo))
            {
                if (buf != IntPtr.Zero) { Marshal.FreeHGlobal(buf); buf = IntPtr.Zero; bufSize = 0; }
            }
        }

        public static List<Item> Read()
        {
            List<Item> list = new List<Item>(400);
            lock (typeof(ProcInfo))
            {
                if (buf == IntPtr.Zero) { bufSize = 1 << 20; buf = Marshal.AllocHGlobal(bufSize); }

                int status, need;
                while (true)
                {
                    status = NtQuerySystemInformation(SystemProcessInformation, buf, bufSize, out need);
                    if (status != STATUS_INFO_LENGTH_MISMATCH) break;
                    Marshal.FreeHGlobal(buf);
                    bufSize = Math.Max(bufSize * 2, need + (64 << 10));
                    buf = Marshal.AllocHGlobal(bufSize);
                }
                if (status < 0) return list;

                long off = 0;
                while (true)
                {
                    IntPtr p = IntPtr.Add(buf, (int)off);
                    uint next = (uint)Marshal.ReadInt32(p, 0);
                    long privWs = Marshal.ReadInt64(p, 8);
                    long user = Marshal.ReadInt64(p, 40);
                    long kernel = Marshal.ReadInt64(p, 48);
                    int nameLen = (ushort)Marshal.ReadInt16(p, 56);
                    IntPtr nameBuf = Marshal.ReadIntPtr(p, 64);
                    long pid = Marshal.ReadIntPtr(p, 80).ToInt64();
                    long readBytes = Marshal.ReadInt64(p, 232);
                    long writeBytes = Marshal.ReadInt64(p, 240);

                    if (pid != 0)
                    {
                        Item it = new Item();
                        it.Pid = (uint)pid;
                        long createdAt = Marshal.ReadInt64(p, 32);
                        KeyValuePair<long, string> ce;
                        if (pidExe.TryGetValue((uint)pid, out ce) && ce.Key == createdAt) it.Exe = ce.Value;
                        else
                        {
                            it.Exe = (nameLen > 0 && nameBuf != IntPtr.Zero) ? Marshal.PtrToStringUni(nameBuf, nameLen / 2) : (pid == 4 ? "System" : "");
                            pidExe[(uint)pid] = new KeyValuePair<long, string>(createdAt, it.Exe);
                        }
                        it.Session = (uint)Marshal.ReadInt32(p, 100);
                        it.Ppid = (uint)Marshal.ReadIntPtr(p, 88).ToInt64();
                        it.Created = Marshal.ReadInt64(p, 32);
                        it.Path = PathOf(it.Pid);
                        string pkgName;
                        it.Pkg = pidPkg.TryGetValue(it.Pid, out pkgName) ? pkgName : "";
                        it.App = AppNameFor(it.Path, it.Exe);
                        it.Eco = it.Pid > 4 && EcoOf(it.Pid);
                        it.Cmd = (it.Path.Length > 0 && !it.Path.StartsWith(winDirPath, StringComparison.OrdinalIgnoreCase)) ? CmdOf(it.Pid) : "";
                        it.CpuTime100ns = (ulong)(user + kernel);
                        it.MemBytes = (ulong)privWs;
                        it.IoBytes = (ulong)(readBytes + writeBytes);
                        list.Add(it);
                    }

                    if (next == 0) break;
                    off += next;
                }

                // forget processes that are gone
                HashSet<uint> live = new HashSet<uint>();
                foreach (Item it in list) live.Add(it.Pid);
                List<uint> dead = new List<uint>();
                foreach (uint k in pidPath.Keys) if (!live.Contains(k)) dead.Add(k);
                foreach (uint k in pidExe.Keys) if (!live.Contains(k) && !dead.Contains(k)) dead.Add(k);
                foreach (uint k in dead) { pidPath.Remove(k); pidPkg.Remove(k); pidEco.Remove(k); pidCmd.Remove(k); pidExe.Remove(k); }
            }
            return list;
        }
    }
}