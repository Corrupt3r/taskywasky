using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Foundation;

namespace taskywasky
{
    public sealed partial class MainWindow : Window
    {
        const int SampleIntervalMs = 200;                    // main pages refresh rate
        const int HistoryLength = 60000 / SampleIntervalMs;  // always 60 seconds of history
        const double FanGraphMaxRpm = 6000.0;
        const double TempGraphMinC = 20.0;
        const double TempGraphMaxC = 100.0;
        const double GiB = 1024.0 * 1024.0 * 1024.0;
        const int BatteryMeasureSeconds = 5;                 // how long the battery button averages the drain

        // Left-hand tiles
        const int MiniIntervalMs = 500;       // how often a new point is added to a tile graph
        const int MiniPoints = 60000 / MiniIntervalMs;  // 60 seconds per tile graph
        const double MiniSmoothing = 0.5;     // 1 = raw values, lower = smoother
        const int TileTextIntervalMs = 1000;  // tile numbers update once per second
        const double DragStartDistance = 14.0; // how far you must drag a tile before it starts moving

        // Page numbers (the Tag on each tile in MainWindow.xaml).
        const int PageCpu = 0, PageMem = 1, PageGpu = 2, PageFan = 3, PageTemps = 4,
                  PageDisk = 5, PageWifi = 6, PageBattery = 7;

        [StructLayout(LayoutKind.Sequential)]
        struct SysFileTime { public uint Low; public uint High; }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatusEx
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out SysFileTime idle, out SysFileTime kernel, out SysFileTime user);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

        readonly List<(long Ms, double Value)> cpuTrace = NewTrace();
        readonly List<(long Ms, double Value)> memTrace = NewTrace();
        readonly List<(long Ms, double Value)> gpuTrace = NewTrace();   // one timed point per poll, last 60 seconds
        readonly List<(long Ms, double Value)> fanTrace = NewTrace();   // one timed point per poll, last 60 seconds
        readonly List<(long Ms, double Value)> tempTrace = NewTrace();   // one timed point per poll, last 60 seconds
        readonly List<(long Ms, double Value)> diskTrace = NewTrace();
        readonly List<(long Ms, double Value)> wifiTrace = NewTrace();      // raw Mbps (scaled when drawn)
        readonly double[] batteryHistory = new double[HistoryLength];
        readonly DispatcherTimer timer = new DispatcherTimer();
        readonly DispatcherTimer miniTimer = new DispatcherTimer();
        readonly DispatcherTimer textTimer = new DispatcherTimer();
        readonly Stopwatch clock = Stopwatch.StartNew();

        // Colors
        readonly Windows.UI.Color cpuColor = ColorHelper.FromArgb(255, 17, 125, 187);    // blue
        readonly Windows.UI.Color memColor = ColorHelper.FromArgb(255, 30, 99, 191);     // Task Manager-style blue
        readonly Windows.UI.Color gpuColor = ColorHelper.FromArgb(255, 139, 18, 174);    // purple
        readonly Windows.UI.Color fanColor = ColorHelper.FromArgb(255, 140, 140, 140);   // grey
        readonly Windows.UI.Color tempColor = ColorHelper.FromArgb(255, 217, 102, 15);   // orange
        readonly Windows.UI.Color diskColor = ColorHelper.FromArgb(255, 67, 160, 71);    // green
        readonly Windows.UI.Color wifiColor = ColorHelper.FromArgb(255, 214, 40, 40);    // red
        readonly Windows.UI.Color batteryColor = ColorHelper.FromArgb(255, 240, 190, 40); // yellow

        // Tile graphs
        readonly MiniGraph cpuMini, memMini, gpuMini, fanMini, tempMini, diskMini, wifiMini, batteryMini;
        double cpuSmooth, memSmooth, gpuSmooth, fanSmooth, tempSmooth, diskSmooth, wifiSmooth, batterySmooth;
        long lastMiniPushMs;

        // Drag to rearrange tiles
        bool suppressSelection;
        bool pressActive, dragActive;
        Point pressPoint;
        int dragSource = -1, dragTarget = -1;   // dragTarget = the position the tile will end up at
        double[] slotCenters = new double[0];
        TranslateTransform[] slotShift = new TranslateTransform[0];

        ulong prevIdle, prevKernel, prevUser;
        bool havePrev;
        double cpuNow, memNow;
        double memUsedGb, memAvailGb, memTotalGb;
        double fanPctNow, tempPctNow;
        int selected = 0;
        string cpuName = "CPU";
        string gpuName = "GPU";
        bool uiReady;   // true once the constructor has finished (controls exist)

        // CPU page details (read about once per second in the background)
        volatile bool cpuBusy;
        long lastCpuPollMs = -10000;
        volatile CpuInfo.Snapshot cpuSnap = new CpuInfo.Snapshot();

        // Memory page details (read about once per second in the background)
        volatile bool memBusy;
        long lastMemPollMs = -10000;
        volatile MemInfo.Snapshot memSnap = new MemInfo.Snapshot();

        // Disk + Wi-Fi (read in the background)
        volatile bool diskBusy, wifiBusy;
        double diskPct, diskReadBps, diskWriteBps;
        string diskError = "";
        double wifiSendBps, wifiRecvBps, wifiLinkBps;
        string wifiName = "Wi-Fi";
        string wifiError = "";
        double wifiMbpsNow, wifiPctNow;
        double wifiScale = 1.0;   // current top of the Wi-Fi graph in Mbps (changes with traffic)

        // Battery (live)
        double batteryPct;
        bool batteryPlugged;
        bool batteryPresent = true;
        double batteryHealth = double.NaN;     // read once at launch
        double batteryFullMwh;                 // read once at launch
        string batteryCapacityText = "n/a";    // read once at launch
        string batteryTimeText = "Press the button";
        bool batteryMeasuring;
        DateTime batteryCalcTime = DateTime.MinValue;   // when the time remaining was last calculated

        // Battery page (history chart + apps)
        BatteryHistory.Result batData;
        bool batLoading, batLoaded, batShowMore;
        readonly List<BatterySample> appSamples = new List<BatterySample>();  // charge recorded while this app runs
        DateTime lastAppSampleTime = DateTime.MinValue;
        DateTime lastBatRefreshTime = DateTime.MinValue;
        List<BatterySample> batChart = new List<BatterySample>();
        DateTime batT0, batT1;
        double batSpanSec = 1;
        const double BatLeft = 46, BatRight = 14, BatTop = 12, BatBottom = 26;   // chart padding (px)
        Line batHoverLine;
        Ellipse batHoverDot;
        Border batTip;
        TextBlock batTipText;

        // Written by background tasks, read on the UI thread.
        volatile bool sensorBusy;
        volatile bool fanOk;
        int fanRpm;
        string fanStatus = "Starting";
        double hottestC = double.NaN;
        double coolestC = double.NaN;
        string hottestName = "";
        string thermalError = "";
        volatile List<KeyValuePair<string, double>> zoneList = new List<KeyValuePair<string, double>>();

        volatile bool gpuBusy;
        // one timer per page, so each can have its own polling rate
        readonly DispatcherTimer cpuTimer = new DispatcherTimer();
        readonly DispatcherTimer memTimer = new DispatcherTimer();
        readonly DispatcherTimer diskTimer = new DispatcherTimer();
        readonly DispatcherTimer wifiTimer = new DispatcherTimer();
        int cpuPollMs = 200, memPollMs = 200, diskPollMs = 300, wifiPollMs = 300;
        readonly DispatcherTimer sensorTimer = new DispatcherTimer();   // reads temps at tempPollMs
        readonly DispatcherTimer fanTimer = new DispatcherTimer();      // reads the fan at fanPollMs
        volatile bool fanBusy;
        volatile int fanPollMs = 100;                                   // button values: see Presets
        readonly DispatcherTimer gpuTimer = new DispatcherTimer();      // reads the GPU at gpuPollMs
        volatile int tempPollMs = 100, gpuPollMs = 300;           // read intervals, separate per page (button values: see Presets)
        int rateShownFor = -1;
        DateTime lastBatTile = DateTime.MinValue;                 // battery tile graph is rebuilt every 10 minutes
        double gpuPct, gpuDedicatedGb, gpuSharedGb;
        string gpuEngine = "";
        string gpuError = "";

        // Temps page: one cell per sensor, built when the sensor list changes.
        string zoneKey = "";
        readonly List<TextBlock> zoneValueBlocks = new List<TextBlock>();

        public MainWindow()
        {
            InitializeComponent();
            Title = "taskywasky";
            AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 720));

            // Custom title bar (drawn by AppTitleBar in MainWindow.xaml).
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(AppTitleBar);
            ApplyTitleBarColor();

            try
            {
                object v = Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
                    "ProcessorNameString", "");
                string s = v == null ? "" : v.ToString();
                if (!string.IsNullOrWhiteSpace(s)) cpuName = s.Trim();
            }
            catch { }

            gpuName = FindGpuName();

            // RAM type / speed / slots: read once per app launch.
            Task.Run(() => MemInfo.ReadHardware());

            // CPU base speed / sockets / cores / caches: read once per app launch.
            Task.Run(() => CpuInfo.ReadStatic());

            // Battery health and size: read once per app launch.
            Task.Run(() =>
            {
                BatteryInfo.Detail d = BatteryInfo.ReadDetail();
                if (d.FullMwh.HasValue) batteryFullMwh = d.FullMwh.Value;
                if (d.FullMwh.HasValue && d.DesignMwh.HasValue && d.DesignMwh.Value > 0)
                    batteryHealth = d.FullMwh.Value * 100.0 / d.DesignMwh.Value;

                // mAh = mWh / volts, using the voltage the battery reports right now.
                double mv = BatteryInfo.ReadVoltageMv();
                if (!double.IsNaN(mv) && d.FullMwh.HasValue && d.DesignMwh.HasValue)
                {
                    double volts = mv / 1000.0;
                    batteryCapacityText = (d.FullMwh.Value / volts).ToString("N0") + " / "
                                          + (d.DesignMwh.Value / volts).ToString("N0") + " mAh";
                }
            });

            cpuMini = new MiniGraph(cpuColor, MiniPoints);
            memMini = new MiniGraph(memColor, MiniPoints);
            gpuMini = new MiniGraph(gpuColor, MiniPoints);
            fanMini = new MiniGraph(fanColor, MiniPoints);
            tempMini = new MiniGraph(tempColor, MiniPoints);
            diskMini = new MiniGraph(diskColor, MiniPoints);
            wifiMini = new MiniGraph(wifiColor, MiniPoints);
            batteryMini = new MiniGraph(batteryColor, MiniPoints);
            CpuMini.Child = cpuMini.Root;
            MemMini.Child = memMini.Root;
            GpuMini.Child = gpuMini.Root;
            FanMini.Child = fanMini.Root;
            TempMini.Child = tempMini.Root;
            DiskMini.Child = diskMini.Root;
            WifiMini.Child = wifiMini.Root;
            BatteryMini.Child = batteryMini.Root;


            // Drag-to-rearrange handlers (handledEventsToo = true so the list's own handling doesn't hide them).
            NavList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(NavList_PointerPressed), true);
            NavList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(NavList_PointerMoved), true);
            NavList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(NavList_PointerReleased), true);
            NavList.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(NavList_PointerCaptureLost), true);
            NavList.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(NavList_PointerCaptureLost), true);

            LoadRates();       // the saved polling rates: before any page is drawn and before the timers start
            SampleCpu();       // baseline for the CPU delta
            SampleMemory();
            Sample();
            UpdateTiles();
            NavList.SelectedIndex = 0;
            Nav.SelectedItem = ProcItem;   // the app opens on the Processes tab
            CustomizeStart();              // Customizations tab: restore the saved toggles
            Nav.Loaded += Nav_Loaded;

            timer.Interval = TimeSpan.FromMilliseconds(SampleIntervalMs);
            timer.Tick += OnTick;
            timer.Start();

            ShowProcRate();
            ShowPerfRates();

            cpuTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageCpu));
            cpuTimer.Tick += (a, b) => { SampleCpu(); PollCpu(); AddPoint(cpuTrace, cpuNow, PageCpu); };
            cpuTimer.Start();

            memTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageMem));
            memTimer.Tick += (a, b) => { SampleMemory(); PollMemory(); AddPoint(memTrace, memNow, PageMem); };
            memTimer.Start();

            diskTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageDisk));
            diskTimer.Tick += (a, b) => { AddPoint(diskTrace, Math.Max(0, Math.Min(100, diskPct)), PageDisk); PollDisk(); };
            diskTimer.Start();

            wifiTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageWifi));
            wifiTimer.Tick += (a, b) => { AddWifiPoint(); PollWifi(); };
            wifiTimer.Start();

            // first readings right away
            PollCpu();
            PollMemory();
            PollDisk();
            PollWifi();

            sensorTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageTemps));
            sensorTimer.Tick += (a, b) => { AddPoint(tempTrace, tempPctNow, PageTemps); PollSensors(); };
            sensorTimer.Start();

            fanTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageFan));
            fanTimer.Tick += (a, b) => { AddPoint(fanTrace, fanOk ? Math.Min(100.0, fanRpm * 100.0 / FanGraphMaxRpm) : 0, PageFan); PollFan(); };
            fanTimer.Start();

            gpuTimer.Interval = TimeSpan.FromMilliseconds(EffectiveMs(PageGpu));
            gpuTimer.Tick += (a, b) => { AddPoint(gpuTrace, Math.Max(0, Math.Min(100, gpuPct)), PageGpu); PollGpu(); };
            gpuTimer.Start();

            miniTimer.Interval = TimeSpan.FromMilliseconds(MiniIntervalMs);
            miniTimer.Tick += OnMiniTick;
            lastMiniPushMs = clock.ElapsedMilliseconds;
            miniTimer.Start();

            textTimer.Interval = TimeSpan.FromMilliseconds(TileTextIntervalMs);
            textTimer.Tick += OnTextTick;
            textTimer.Start();

            // Runs once per rendered frame: slides the tile graphs smoothly between points.
            CompositionTarget.Rendering += OnRendering;

            MemoryTrim.Start();
            uiReady = true;
        }

        static string FindGpuName()
        {
            try
            {
                using (RegistryKey cls = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc9-08002be10318}"))
                {
                    if (cls != null)
                    {
                        foreach (string sub in cls.GetSubKeyNames())
                        {
                            using (RegistryKey k = cls.OpenSubKey(sub))
                            {
                                if (k == null) continue;
                                string d = k.GetValue("DriverDesc") as string;
                                if (d != null
                                    && d.IndexOf("Basic", StringComparison.OrdinalIgnoreCase) < 0
                                    && d.IndexOf("Remote", StringComparison.OrdinalIgnoreCase) < 0)
                                    return d;
                            }
                        }
                    }
                }
            }
            catch { }
            return "GPU";
        }

        // Re-measure once after the first real layout (fixes the wrong first layout at launch).
        void Nav_Loaded(object sender, RoutedEventArgs e)
        {
            Nav.InvalidateMeasure();
            Nav.UpdateLayout();
            DrawGrid();
            Redraw();
        }

        [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
        static extern int SetOwnFrame(IntPtr hwnd, int attr, ref int value, int size);

        void ApplyTitleBarColor()
        {
            // Tell Windows this window is dark, so no light frame shows along the top edge when maximized.
            IntPtr own = WinRT.Interop.WindowNative.GetWindowHandle(this);
            int dark = 1, caption = 0x202020;
            SetOwnFrame(own, 20, ref dark, 4);      // 20 = immersive dark mode
            SetOwnFrame(own, 35, ref caption, 4);   // 35 = caption color (same as the title bar)

            if (!AppWindowTitleBar.IsCustomizationSupported()) return;
            AppWindowTitleBar tb = AppWindow.TitleBar;

            // Height of the minimize / maximize / close buttons.
            // Standard = 32 px. Tall = 48 px (like Task Manager's title bar).
            tb.PreferredHeightOption = TitleBarHeightOption.Tall;

            Windows.UI.Color bg = ColorHelper.FromArgb(255, 0x20, 0x20, 0x20);
            Windows.UI.Color hover = ColorHelper.FromArgb(255, 0x33, 0x33, 0x33);
            Windows.UI.Color pressed = ColorHelper.FromArgb(255, 0x40, 0x40, 0x40);
            Windows.UI.Color white = ColorHelper.FromArgb(255, 255, 255, 255);
            Windows.UI.Color grey = ColorHelper.FromArgb(255, 150, 150, 150);

            tb.BackgroundColor = bg;
            tb.InactiveBackgroundColor = bg;
            tb.ForegroundColor = white;
            tb.InactiveForegroundColor = grey;
            tb.ButtonBackgroundColor = bg;
            tb.ButtonInactiveBackgroundColor = bg;
            tb.ButtonHoverBackgroundColor = hover;
            tb.ButtonPressedBackgroundColor = pressed;
            tb.ButtonForegroundColor = white;
            tb.ButtonHoverForegroundColor = white;
            tb.ButtonPressedForegroundColor = white;
            tb.ButtonInactiveForegroundColor = grey;
        }

        static ulong ToU64(SysFileTime t) { return ((ulong)t.High << 32) | t.Low; }

        void SampleCpu()
        {
            if (GetSystemTimes(out SysFileTime idle, out SysFileTime kernel, out SysFileTime user))
            {
                ulong i = ToU64(idle), k = ToU64(kernel), u = ToU64(user);
                if (havePrev)
                {
                    ulong di = i - prevIdle, dk = k - prevKernel, du = u - prevUser;
                    ulong total = dk + du; // kernel time already includes idle time
                    cpuNow = total == 0 ? 0 : (double)(total - di) * 100.0 / total;
                    if (cpuNow < 0) cpuNow = 0;
                    if (cpuNow > 100) cpuNow = 100;
                }
                prevIdle = i; prevKernel = k; prevUser = u; havePrev = true;
            }
        }

        void SampleMemory()
        {
            MemoryStatusEx m = new MemoryStatusEx();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MemoryStatusEx));
            if (GlobalMemoryStatusEx(ref m))
            {
                memTotalGb = m.ullTotalPhys / GiB;
                memAvailGb = m.ullAvailPhys / GiB;
                memUsedGb = memTotalGb - memAvailGb;
                memNow = memTotalGb <= 0 ? 0 : memUsedGb * 100.0 / memTotalGb;
            }
        }

        void Sample()
        {
            double bp;
            bool plug, pres;
            if (BatteryInfo.ReadQuick(out bp, out plug, out pres))
            {
                batteryPct = bp;
                if (plug != batteryPlugged && !batteryMeasuring)
                {
                    // plugged in or unplugged: an old "Infinite (plugged in)" or "~2 h" answer is out of date now
                    batteryTimeText = "Press the button";
                    batteryCalcTime = DateTime.MinValue;
                }
                batteryPlugged = plug;
                batteryPresent = pres;
                RecordBatterySample();
            }

            double fanPct = fanOk ? Math.Min(100.0, fanRpm * 100.0 / FanGraphMaxRpm) : 0;
            double tempPct = 0;
            if (!double.IsNaN(hottestC))
            {
                tempPct = (hottestC - TempGraphMinC) / (TempGraphMaxC - TempGraphMinC) * 100.0;
                if (tempPct < 0) tempPct = 0;
                if (tempPct > 100) tempPct = 100;
            }
            fanPctNow = fanPct;
            tempPctNow = tempPct;

            Push(batteryHistory, batteryPresent ? batteryPct : 0);
        }

        // Wi-Fi graph: the scale follows the biggest value in the last 60 seconds.
        void AddWifiPoint()
        {
            wifiMbpsNow = (wifiSendBps + wifiRecvBps) / 1e6;
            double peak = wifiMbpsNow;
            foreach ((long Ms, double Value) p in wifiTrace) if (p.Value > peak) peak = p.Value;
            wifiScale = NiceScale(peak);
            wifiPctNow = Math.Min(100.0, wifiMbpsNow / wifiScale * 100.0);
            AddPoint(wifiTrace, wifiMbpsNow, PageWifi);
        }

        // Keeps a charge sample every 30 seconds while the app runs (used if Windows' history can't be read).
        void RecordBatterySample()
        {
            if (!batteryPresent) return;
            DateTime now = DateTime.Now;
            if ((now - lastAppSampleTime).TotalSeconds < 30) return;
            lastAppSampleTime = now;

            BatterySample s = new BatterySample();
            s.Time = now;
            s.Percent = batteryPct;
            s.Ac = batteryPlugged;
            s.State = "active";
            appSamples.Add(s);
            if (appSamples.Count > 20000) appSamples.RemoveAt(0);
        }

        // Smallest "round" graph top (in Mbps) that fits the peak. Never below 1 Mbps.
        static double NiceScale(double peak)
        {
            double[] steps = { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000 };
            foreach (double s in steps) if (peak <= s) return s;
            return Math.Ceiling(peak / 1000.0) * 1000.0;
        }

        void PollCpu()
        {
            if (cpuBusy) return;
            long now = clock.ElapsedMilliseconds;
            if (now - lastCpuPollMs < 1000) return;   // about once per second
            lastCpuPollMs = now;
            cpuBusy = true;
            Task.Run(() =>
            {
                try
                {
                    cpuSnap = CpuInfo.ReadDynamic();
                }
                catch { }
                finally
                {
                    cpuBusy = false;
                }
            });
        }

        void PollMemory()
        {
            if (memBusy) return;
            long now = clock.ElapsedMilliseconds;
            if (now - lastMemPollMs < 1000) return;   // about once per second
            lastMemPollMs = now;
            memBusy = true;
            Task.Run(() =>
            {
                try
                {
                    memSnap = MemInfo.ReadDynamic();
                }
                catch { }
                finally
                {
                    memBusy = false;
                }
            });
        }

        void PollDisk()
        {
            if (diskBusy) return;
            diskBusy = true;
            Task.Run(() =>
            {
                try
                {
                    double a, r, w;
                    string err;
                    if (IoInfo.TryReadDisk(out a, out r, out w, out err))
                    {
                        diskPct = a;
                        diskReadBps = r;
                        diskWriteBps = w;
                        diskError = "";
                    }
                    else
                    {
                        diskError = err;
                    }
                }
                catch (Exception ex)
                {
                    diskError = ex.Message;
                }
                finally
                {
                    diskBusy = false;
                }
            });
        }

        void PollWifi()
        {
            if (wifiBusy) return;
            wifiBusy = true;
            Task.Run(() =>
            {
                try
                {
                    double snd, rcv, link;
                    string name, err;
                    if (IoInfo.TryReadWifi(out snd, out rcv, out link, out name, out err))
                    {
                        wifiSendBps = snd;
                        wifiRecvBps = rcv;
                        wifiLinkBps = link;
                        wifiName = name;
                        wifiError = "";
                    }
                    else
                    {
                        wifiError = err;
                        wifiSendBps = 0;
                        wifiRecvBps = 0;
                    }
                }
                catch (Exception ex)
                {
                    wifiError = ex.Message;
                }
                finally
                {
                    wifiBusy = false;
                }
            });
        }

        void PollGpu()
        {
            if (gpuBusy) return;
            gpuBusy = true;
            Task.Run(() =>
            {
                try
                {
                    double util, ded, sh;
                    string eng, err;
                    if (Gpu.TryRead(out util, out eng, out ded, out sh, out err))
                    {
                        gpuPct = util;
                        gpuEngine = eng;
                        gpuDedicatedGb = ded;
                        gpuSharedGb = sh;
                        gpuError = "";
                    }
                    else
                    {
                        gpuError = err;
                    }
                }
                catch (Exception ex)
                {
                    gpuError = ex.Message;
                }
                finally
                {
                    gpuBusy = false;
                }
            });
        }

        void PollFan()
        {
            if (fanBusy) return;
            fanBusy = true;
            Task.Run(() =>
            {
                try
                {
                    int rpm;
                    if (SurfaceFan.TryRead(out rpm))
                    {
                        fanRpm = rpm;
                        fanOk = true;
                        fanStatus = rpm > 0 ? "Awake" : "Idle";
                    }
                    else
                    {
                        fanOk = false;
                        fanStatus = SurfaceFan.LastError.Length > 0 ? SurfaceFan.LastError : "Unavailable";
                    }
                }
                catch (Exception ex)
                {
                    fanOk = false;
                    fanStatus = ex.Message;
                }
                finally
                {
                    fanBusy = false;
                }
            });
        }

        void PollSensors()
        {
            if (sensorBusy) return;
            sensorBusy = true;
            Task.Run(() =>
            {
                try
                {
                    List<KeyValuePair<string, double>> zones;
                    string err;
                    if (Thermal.TryRead(out zones, out err))
                    {
                        thermalError = "";
                        double best = double.NaN, low = double.NaN;
                        string bestName = "";
                        foreach (KeyValuePair<string, double> z in zones)
                        {
                            if (double.IsNaN(best) || z.Value > best) { best = z.Value; bestName = z.Key; }
                            if (double.IsNaN(low) || z.Value < low) low = z.Value;
                        }
                        hottestC = best;
                        coolestC = low;
                        hottestName = bestName;
                        zoneList = zones;
                    }
                    else
                    {
                        thermalError = err;
                    }
                }
                catch (Exception ex)
                {
                    thermalError = ex.Message;
                }
                finally
                {
                    sensorBusy = false;
                }
            });
        }

        static void Push(double[] arr, double value)
        {
            Array.Copy(arr, 1, arr, 0, arr.Length - 1);
            arr[arr.Length - 1] = value;
        }

        static double Ema(double current, double target)
        {
            return current + MiniSmoothing * (target - current);
        }

        // Size text like Task Manager: "1.5 GB" from 1 GB up, otherwise "932 MB".
        static string Sz(double bytes)
        {
            if (double.IsNaN(bytes)) return "n/a";
            if (bytes < 0) bytes = 0;
            double gb = bytes / GiB;
            if (gb >= 1.0) return gb.ToString("0.0") + " GB";
            return (bytes / 1048576.0).ToString("0") + " MB";
        }

        // Cache size like Task Manager: "36.0 MB" or "512 KB".
        static string CacheText(double bytes)
        {
            if (bytes <= 0) return "n/a";
            if (bytes >= 1048576.0) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1024.0).ToString("0") + " KB";
        }

        // Network speed from bits per second: "12.3 Mbps" or "450 Kbps".
        static string BitRate(double bps)
        {
            if (bps >= 1e6) return (bps / 1e6).ToString("0.0") + " Mbps";
            return (bps / 1e3).ToString("0") + " Kbps";
        }

        // Disk speed from bytes per second: "12.3 MB/s" or "450 KB/s".
        static string ByteRate(double bytesPerSec)
        {
            if (bytesPerSec >= 1048576.0) return (bytesPerSec / 1048576.0).ToString("0.0") + " MB/s";
            return (bytesPerSec / 1024.0).ToString("0") + " KB/s";
        }

        static string MbpsText(double mbps)
        {
            return mbps.ToString("0.##") + " Mbps";
        }

        static string FormatHours(double hours)
        {
            int totalMin = (int)Math.Round(hours * 60.0);
            return (totalMin / 60) + " h " + (totalMin % 60).ToString("00") + " min";
        }

        // "just now", "42 s ago", "3 min ago", "1 h 05 min ago"
        static string AgoText(DateTime then)
        {
            TimeSpan d = DateTime.Now - then;
            if (d.TotalSeconds < 5) return "just now";
            if (d.TotalSeconds < 60) return (int)d.TotalSeconds + " s ago";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
            return (int)d.TotalHours + " h " + d.Minutes.ToString("00") + " min ago";
        }

        // ---------------- Polling rate (every page with the control has its own setting) ----------------

        bool settingRate;

        int CurrentPollMs() { return EffectiveMs(selected); }

        // What the Slow, Normal, Fast and Realtime buttons mean on each page.
        static int[] Presets(int page)
        {
            if (page == PageCpu || page == PageMem) return new[] { 800, 200, 100, 50 };
            if (page == PageGpu) return new[] { 800, 300, 100, 50 };
            if (page == PageDisk || page == PageWifi) return new[] { 600, 300, 100, 50 };
            return new[] { 1000, 300, 100, 50 };   // Temps and Fan (Fan cannot use 50)
        }

        void Rate_Tapped(object sender, TappedRoutedEventArgs e)
        {
            SetPollRate(Presets(selected)[Grid.GetColumn((FrameworkElement)sender)]);
        }

        void RateMore_Tapped(object sender, TappedRoutedEventArgs e)
        {
            FrameworkElement anchor = (FrameworkElement)sender;
            bool hasButton = selected == PageFan;
            RateTempRow.Visibility = hasButton ? Visibility.Visible : Visibility.Collapsed;

            // Open downward, or upward if the dropdown with the button would not fit below; its button then goes on top.
            const double FanFlyoutHeight = 170;
            double below = anchor.XamlRoot.Size.Height - anchor.TransformToVisual(null).TransformPoint(new Point(0, 0)).Y - anchor.ActualHeight;
            bool up = hasButton && below < FanFlyoutHeight;

            RateFlyoutPanel.Children.Remove(RateTempRow);
            RateFlyoutPanel.Children.Insert(up ? 0 : RateFlyoutPanel.Children.Count, RateTempRow);
            RateTempRow.Children.Remove(RateTempLine);                      // the line stays between the button and the interval
            RateTempRow.Children.Insert(up ? RateTempRow.Children.Count : 0, RateTempLine);
            FlyoutBase flyout = FlyoutBase.GetAttachedFlyout(anchor);
            flyout.Placement = up ? FlyoutPlacementMode.TopEdgeAlignedRight : FlyoutPlacementMode.BottomEdgeAlignedRight;
            // the button's highlight sits 6 px from the flyout's edges and from the line
            RateTempRow.Margin = !hasButton ? new Thickness(0) : up ? new Thickness(-10, -6, -10, 0) : new Thickness(-10, 0, -10, -6);
            FlyoutBase.ShowAttachedFlyout(anchor);
        }

        // The dropdown arrow turns over while its flyout is open.
        void RateFlyout_Opening(object sender, object e) { TurnRateArrow(180); }

        void RateFlyout_Closing(FlyoutBase sender, FlyoutBaseClosingEventArgs e) { TurnRateArrow(0); }

        void TurnRateArrow(double angle)
        {
            DoubleAnimation turn = new DoubleAnimation();
            turn.To = angle;
            turn.Duration = new Duration(TimeSpan.FromMilliseconds(220));
            turn.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            Storyboard sb = new Storyboard();
            Storyboard.SetTarget(turn, RateArrowTurn);
            Storyboard.SetTargetProperty(turn, "Angle");
            sb.Children.Add(turn);
            sb.Begin();
        }

        // "Set via temperature": opens Settings (the section for it is not built yet).
        void RateTemp_Click(object sender, RoutedEventArgs e)
        {
            FlyoutBase.GetAttachedFlyout(RateMoreBtn).Hide();
            Nav.SelectedItem = Nav.SettingsItem;
        }

        void RateSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!uiReady || settingRate) return;
            SetPollRate(1000 - (int)Math.Round(e.NewValue) * 50);
        }

        void SetPollRate(int ms)
        {
            if (ms < 50) ms = 50;
            if (ms > 1000) ms = 1000;
            if (selected == PageGpu) gpuPollMs = ms;
            else if (selected == PageFan) fanPollMs = Math.Max(FanMinMs, ms);
            else if (selected == PageCpu) cpuPollMs = ms;
            else if (selected == PageMem) memPollMs = ms;
            else if (selected == PageDisk) diskPollMs = ms;
            else if (selected == PageWifi) wifiPollMs = ms;
            else tempPollMs = ms;
            ApplyRates();   // while the universal rate is on, this choice is kept for when it is off
            SaveRates();
            UpdateRateSelection(true);
        }

        static List<(long Ms, double Value)> NewTrace()
        {
            return new List<(long Ms, double Value)> { (-60000, 0), (0, 0) };   // flat zero line until readings arrive
        }

        // Adds the newest reading at the time it was taken. Points already there never move apart or change,
        // so a new polling rate only affects what is drawn from then on.
        void AddPoint(List<(long Ms, double Value)> trace, double value, int page)
        {
            long now = clock.ElapsedMilliseconds;
            trace.Add((now, value));
            while (trace.Count > 2 && trace[1].Ms <= now - 60000) trace.RemoveAt(0);   // keep one point past the left edge
            if (selected == page && PerfView.Visibility == Visibility.Visible) Redraw();
        }

        // There is one control: it moves into the CPU or Memory page's stats and back to the other pages' row.
        void PlaceRateGroup()
        {
            // RateGroup.Parent can be null before the page has been shown, so the panels are checked directly
            Panel want = selected == PageCpu ? CpuRateHost : selected == PageMem ? MemRateHost : (Panel)GenericStats;
            if (want.Children.Contains(RateGroup)) return;
            foreach (Panel p in new Panel[] { GenericStats, CpuRateHost, MemRateHost }) p.Children.Remove(RateGroup);
            want.Children.Add(RateGroup);
        }

        void UpdateRateSelection(bool animate)
        {
            int ms = CurrentPollMs();
            int idx = Array.IndexOf(Presets(selected), ms);
            RateSep1.Opacity = (idx == 0 || idx == 1) ? 0.0 : 1.0;   // no divider where the selection sits
            RateSep2.Opacity = (idx == 1 || idx == 2) ? 0.0 : 1.0;
            RateSep3.Opacity = (idx == 2 || idx == 3) ? 0.0 : 1.0;
            RateSep4.Opacity = idx == 3 ? 0.0 : 1.0;
            RateRealtime.Opacity = selected == PageFan ? 0.4 : 1.0;   // below the Fan page's 100 ms minimum
            RateRealtime.IsHitTestVisible = selected != PageFan;
            RateThumb.Opacity = idx >= 0 ? 1.0 : 0.0;
            if (idx >= 0)
            {
                // Always moved by an animation (instant when not animating): an earlier animation keeps
                // holding X, so setting X directly would leave the highlight on the old button.
                DoubleAnimation da = new DoubleAnimation();
                da.To = idx * 76.0;
                da.Duration = new Duration(TimeSpan.FromMilliseconds(animate ? 200 : 0));
                da.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
                Storyboard sb = new Storyboard();
                Storyboard.SetTarget(da, RateThumbShift);
                Storyboard.SetTargetProperty(da, "X");
                sb.Children.Add(da);
                sb.Begin();
            }
            RateValueText.Text = ms + " ms";
            int minMs = selected == PageFan ? FanMinMs : 50;   // the Fan page stops where its Settings row does
            RateFastText.Text = minMs + " ms (fastest)";
            settingRate = true;
            RateSlider.Maximum = (1000 - minMs) / 50;
            RateSlider.Value = (1000 - ms) / 50.0;   // left = 1000 ms (lightest), right = 50 ms (fastest)
            settingRate = false;
        }

        void OnTick(object sender, object e)
        {
            Sample();
            if (PerfView.Visibility == Visibility.Visible)
            {
                UpdateText();
                Redraw();
            }
        }

        // Adds one new point to each tile graph (smoothed a little).
        void OnMiniTick(object sender, object e)
        {
            cpuSmooth = Ema(cpuSmooth, cpuNow);
            memSmooth = Ema(memSmooth, memNow);
            gpuSmooth = Ema(gpuSmooth, gpuPct);
            fanSmooth = Ema(fanSmooth, fanPctNow);
            tempSmooth = Ema(tempSmooth, tempPctNow);
            diskSmooth = Ema(diskSmooth, diskPct);
            wifiSmooth = Ema(wifiSmooth, wifiPctNow);
            batterySmooth = Ema(batterySmooth, batteryPresent ? batteryPct : 0);

            cpuMini.Push(cpuSmooth);
            memMini.Push(memSmooth);
            gpuMini.Push(gpuSmooth);
            fanMini.Push(fanSmooth);
            tempMini.Push(tempSmooth);
            diskMini.Push(diskSmooth);
            wifiMini.Push(wifiSmooth);

            lastMiniPushMs = clock.ElapsedMilliseconds;
        }

        // Tile numbers update once per second.
        void OnTextTick(object sender, object e)
        {
            UpdateTiles();

            // Battery history loads the first time the Performance tab is opened (see Nav_SelectionChanged);
            // the tile graph (last 24 h) is rebuilt every 10 minutes.
            if ((DateTime.Now - lastBatTile).TotalMinutes >= 10) RebuildBatteryTile();

            // Keep the battery chart's "now" end fresh (no powercfg call, just redraws).
            if (selected == PageBattery && PerfView.Visibility == Visibility.Visible && batLoaded
                && (DateTime.Now - lastBatRefreshTime).TotalSeconds >= 30)
                RefreshBatteryView();
        }

        // The tile graphs only redraw while the Performance tab is showing; their values keep updating either way.
        void SetMinisActive(bool on)
        {
            cpuMini.Active = on;
            memMini.Active = on;
            gpuMini.Active = on;
            fanMini.Active = on;
            tempMini.Active = on;
            diskMini.Active = on;
            wifiMini.Active = on;
            batteryMini.Active = on;
        }

        // Every frame: slide the tile graphs left by the fraction of time since the last point.
        void OnRendering(object sender, object e)
        {
            if (PerfView.Visibility != Visibility.Visible) return;
            double f = (clock.ElapsedMilliseconds - lastMiniPushMs) / (double)MiniIntervalMs;
            if (f < 0) f = 0;
            if (f > 1) f = 1;
            cpuMini.Scroll(f);
            memMini.Scroll(f);
            gpuMini.Scroll(f);
            fanMini.Scroll(f);
            tempMini.Scroll(f);
            diskMini.Scroll(f);
            wifiMini.Scroll(f);
        }

        void UpdateTiles()
        {
            CpuTile.Text = cpuNow.ToString("0") + "%";
            MemTile.Text = memUsedGb.ToString("0.0") + "/" + memTotalGb.ToString("0.0") + " GB ("
                           + memNow.ToString("0") + "%)";
            GpuTile.Text = gpuPct.ToString("0") + "%";
            FanTile.Text = fanOk ? fanRpm + " RPM" : "n/a";
            TempTile.Text = HottestText();
            DiskTile.Text = diskPct.ToString("0") + "%";
            WifiTile.Text = "(" + BitRate(wifiSendBps + wifiRecvBps) + ")";
            BatteryTile.Text = batteryPresent
                ? batteryPct.ToString("0") + "%" + (batteryPlugged ? " (plugged in)" : "")
                : "n/a";
        }

        void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
        {
            string tag = "";
            if (args.IsSettingsSelected)
            {
                tag = "Settings";
            }
            else
            {
                NavigationViewItem item = args.SelectedItemContainer as NavigationViewItem;
                if (item != null && item.Tag != null) tag = item.Tag.ToString();
            }

            bool perf = tag == "Performance";
            bool procs = tag == "Processes";
            PerfView.Visibility = perf ? Visibility.Visible : Visibility.Collapsed;
            SetMinisActive(perf);
            ProcView.Visibility = procs ? Visibility.Visible : Visibility.Collapsed;
            bool startup = tag == "Startup apps";
            StartView.Visibility = startup ? Visibility.Visible : Visibility.Collapsed;
            bool settings = tag == "Settings";
            SettingsView.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            SettingsPageShown(settings);
            PlaceholderView.Visibility = (perf || procs || startup || settings) ? Visibility.Collapsed : Visibility.Visible;
            SetProcessesActive(procs);
            SetStartupActive(startup);
            PlaceholderText.Text = tag + " - coming soon";
            if (perf) { UpdateText(); Redraw(); }
            if (perf && !batLoaded && !batLoading) LoadBatteryData();   // first visit: load the battery history now
            MemoryTrim.TrimSoon();
        }

        void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressSelection) return;
            ListViewItem item = NavList.SelectedItem as ListViewItem;
            if (item == null || item.Tag == null) return;

            int page;
            if (!int.TryParse(item.Tag.ToString(), out page)) return;
            selected = page;
            UpdateText();
            Redraw();
        }

        // ---------------- Battery page: loading, chart, apps ----------------

        // Runs powercfg in the background (a few seconds). Called when the Battery page is first shown,
        // and again when you press Refresh.
        async void LoadBatteryData()
        {
            if (batLoading) return;
            batLoading = true;
            BatRefresh.IsEnabled = false;
            BatChartStatus.Text = "Loading battery history from Windows (takes a few seconds)...";
            BatAppsStatus.Text = "Loading...";

            try
            {
                double hint = batteryFullMwh;
                BatteryHistory.Result r = await Task.Run(() => BatteryHistory.Load(hint));
                batData = r;
            }
            catch (Exception ex)
            {
                BatteryHistory.Result r = new BatteryHistory.Result();
                r.SamplesError = ex.Message;
                r.AppsError = ex.Message;
                batData = r;
            }
            finally
            {
                batLoading = false;
                batLoaded = true;
                BatRefresh.IsEnabled = true;
            }
            RefreshBatteryView();
            RebuildBatteryTile();
            MemoryTrim.TrimSoon();   // the battery report is big; give the memory back right after
        }

        // Battery tile: a static graph of the last 24 hours (Windows' history plus what this app recorded since).
        void RebuildBatteryTile()
        {
            DateTime now = DateTime.Now, start = now.AddHours(-24);
            List<BatterySample> src = new List<BatterySample>();
            DateTime lastRep = DateTime.MinValue;
            if (batData != null && batData.Samples.Count >= 2)
            {
                src.AddRange(batData.Samples);
                lastRep = batData.Samples[batData.Samples.Count - 1].Time;
            }
            foreach (BatterySample s in appSamples) if (s.Time > lastRep) src.Add(s);
            if (batteryPresent)
            {
                BatterySample live = new BatterySample();
                live.Time = now;
                live.Percent = batteryPct;
                src.Add(live);
            }
            src.Sort((x, y) => x.Time.CompareTo(y.Time));
            if (src.Count < 2) return;

            for (int k = 0; k < MiniPoints; k++)
            {
                DateTime t = start.AddSeconds((now - start).TotalSeconds * k / (MiniPoints - 1));
                double v = src[0].Percent;
                if (t > src[0].Time)
                {
                    v = src[src.Count - 1].Percent;
                    for (int i = 0; i + 1 < src.Count; i++)
                    {
                        if (t >= src[i].Time && t <= src[i + 1].Time)
                        {
                            double span = (src[i + 1].Time - src[i].Time).TotalSeconds;
                            double f = span <= 0 ? 0 : (t - src[i].Time).TotalSeconds / span;
                            v = src[i].Percent + (src[i + 1].Percent - src[i].Percent) * f;
                            break;
                        }
                    }
                }
                batteryMini.PushQuiet(v);
            }
            batteryMini.Refresh();
            batteryMini.Scroll(0);
            lastBatTile = now;
        }

        void BatRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadBatteryData();
        }

        void BatPeriod_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!uiReady) return;
            RefreshBatteryView();
        }

        void BatSeeMore_Click(object sender, RoutedEventArgs e)
        {
            batShowMore = !batShowMore;
            RefreshBatteryView();
        }

        // Rebuilds the chart data, the screen on/off/sleep totals and the app list for the chosen period.
        void RefreshBatteryView()
        {
            if (!uiReady) return;
            lastBatRefreshTime = DateTime.Now;

            double hours = BatPeriod.SelectedIndex == 1 ? 72 : (BatPeriod.SelectedIndex == 2 ? 168 : 24);
            DateTime now = DateTime.Now;
            DateTime start = now.AddHours(-hours);

            bool haveReport = batData != null && batData.Samples.Count >= 2;
            List<BatterySample> src = haveReport ? batData.Samples : new List<BatterySample>(appSamples);

            List<BatterySample> chart = new List<BatterySample>();
            BatterySample before = null;
            foreach (BatterySample s in src)
            {
                if (s.Time < start) { before = s; continue; }
                if (s.Time > now.AddMinutes(1)) continue;
                chart.Add(s);
            }
            if (before != null)
            {
                BatterySample anchor = new BatterySample();
                anchor.Time = start;
                anchor.Percent = before.Percent;
                anchor.Ac = before.Ac;
                anchor.State = before.State;
                anchor.DurSec = before.DurSec;
                chart.Insert(0, anchor);
            }
            if (batteryPresent && (chart.Count == 0 || (now - chart[chart.Count - 1].Time).TotalSeconds > 5))
            {
                BatterySample live = new BatterySample();
                live.Time = now;
                live.Percent = batteryPct;
                live.Ac = batteryPlugged;
                live.State = "active";
                chart.Add(live);
            }

            batChart = chart;
            batT0 = start;
            batT1 = now;

            // Status line under the chart
            if (batLoading)
                BatChartStatus.Text = "Loading battery history from Windows (takes a few seconds)...";
            else if (haveReport)
                BatChartStatus.Text = "";
            else if (batData == null)
                BatChartStatus.Text = "";
            else
                BatChartStatus.Text = "Windows battery history couldn't be read (" + batData.SamplesError
                                      + "). Showing charge recorded since this app started.";

            BuildAppList(start);
            DrawBatteryChart();
        }

        void BuildAppList(DateTime start)
        {
            BatAppList.Children.Clear();
            BatSeeMore.Visibility = Visibility.Collapsed;

            if (batData == null) { BatAppsStatus.Text = batLoading ? "Loading..." : ""; return; }
            if (batData.AppsError.Length > 0) { BatAppsStatus.Text = "Per-app data unavailable: " + batData.AppsError; return; }

            Dictionary<string, double> sums = new Dictionary<string, double>();
            Dictionary<string, string> descs = new Dictionary<string, string>();
            double total = 0;
            foreach (AppEnergy a in batData.Apps)
            {
                if (a.Time.HasValue && a.Time.Value < start) continue;
                double v;
                sums.TryGetValue(a.Name, out v);
                sums[a.Name] = v + a.Energy;
                if (a.Desc.Length > 0 && !descs.ContainsKey(a.Name)) descs[a.Name] = a.Desc;
                total += a.Energy;
            }

            List<KeyValuePair<string, double>> list = new List<KeyValuePair<string, double>>(sums);
            list.Sort((x, y) => y.Value.CompareTo(x.Value));

            if (list.Count == 0 || total <= 0) { BatAppsStatus.Text = "No per-app energy data for this period."; return; }
            BatAppsStatus.Text = "";

            int show = Math.Min(list.Count, batShowMore ? 10 : 5);
            SolidColorBrush bar = new SolidColorBrush(batteryColor);
            for (int i = 0; i < show; i++)
            {
                double share = list[i].Value * 100.0 / total;

                Grid row = new Grid();
                row.Margin = new Thickness(0, 4, 0, 4);
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });

                TextBlock rank = new TextBlock();
                rank.Text = (i + 1).ToString();
                rank.Opacity = 0.7;

                StackPanel name = new StackPanel();
                name.Margin = new Thickness(0, 0, 12, 0);
                TextBlock nameMain = new TextBlock();
                nameMain.Text = (descs.ContainsKey(list[i].Key) ? "System: " : "") + list[i].Key;
                nameMain.TextTrimming = TextTrimming.CharacterEllipsis;
                name.Children.Add(nameMain);

                ProgressBar pb = new ProgressBar();
                pb.Minimum = 0;
                pb.Maximum = 100;
                pb.Value = share;
                pb.Foreground = bar;
                pb.VerticalAlignment = VerticalAlignment.Center;
                pb.Margin = new Thickness(0, 0, 12, 0);

                TextBlock pct = new TextBlock();
                pct.Text = share.ToString("0.#") + "%";
                pct.TextAlignment = TextAlignment.Right;
                pct.Opacity = 0.7;

                Grid.SetColumn(rank, 0);
                Grid.SetColumn(name, 1);
                Grid.SetColumn(pb, 2);
                Grid.SetColumn(pct, 3);
                row.Children.Add(rank);
                row.Children.Add(name);
                row.Children.Add(pb);
                row.Children.Add(pct);
                BatAppList.Children.Add(row);
            }

            if (list.Count > 5)
            {
                BatSeeMore.Visibility = Visibility.Visible;
                BatSeeMore.Content = batShowMore ? "See less" : "See more";
            }
        }

        static TextBlock ChartLabel(string text, double x, double y, double width, TextAlignment align)
        {
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontSize = 11;
            t.Opacity = 0.7;
            t.Width = width;
            t.TextAlignment = align;
            Canvas.SetLeft(t, x);
            Canvas.SetTop(t, y);
            return t;
        }

        double BatX(DateTime t, double w)
        {
            double plotW = w - BatLeft - BatRight;
            double f = (t - batT0).TotalSeconds / batSpanSec;
            if (f < 0) f = 0;
            if (f > 1) f = 1;
            return BatLeft + f * plotW;
        }

        double BatY(double pct, double h)
        {
            double plotH = h - BatTop - BatBottom;
            return BatTop + (1.0 - Math.Max(0, Math.Min(100, pct)) / 100.0) * plotH;
        }

        void DrawBatteryChart()
        {
            if (!uiReady) return;
            BatChartCanvas.Children.Clear();
            batHoverLine = null;
            batHoverDot = null;
            batTip = null;
            batTipText = null;

            double w = BatChartHost.ActualWidth, h = BatChartHost.ActualHeight;
            if (w <= BatLeft + BatRight + 10 || h <= BatTop + BatBottom + 10) return;

            batSpanSec = Math.Max(1.0, (batT1 - batT0).TotalSeconds);
            Windows.UI.Color gridColor = ColorHelper.FromArgb(50, 128, 128, 128);

            // Horizontal gridlines + % labels
            int[] marks = new int[] { 0, 50, 100 };
            foreach (int m in marks)
            {
                double y = BatY(m, h);
                BatChartCanvas.Children.Add(MakeLine(BatLeft, y, w - BatRight, y, gridColor));
                BatChartCanvas.Children.Add(ChartLabel(m + "%", 0, y - 8, BatLeft - 6, TextAlignment.Right));
            }

            // Time labels along the bottom
            bool shortSpan = batSpanSec <= 36 * 3600;
            for (int i = 0; i < 5; i++)
            {
                double f = i / 4.0;
                DateTime t = batT0.AddSeconds(batSpanSec * f);
                double x = BatLeft + f * (w - BatLeft - BatRight);
                BatChartCanvas.Children.Add(MakeLine(x, BatTop, x, h - BatBottom, ColorHelper.FromArgb(30, 128, 128, 128)));
                string txt = shortSpan ? t.ToString("h:mm tt") : t.ToString("ddd h tt");
                double lx = x - 35;
                if (i == 0) lx = x;
                if (i == 4) lx = x - 70;
                TextAlignment al = i == 0 ? TextAlignment.Left : (i == 4 ? TextAlignment.Right : TextAlignment.Center);
                BatChartCanvas.Children.Add(ChartLabel(txt, lx, h - BatBottom + 6, 70, al));
            }

            if (batChart.Count < 2)
            {
                if (BatChartStatus.Text.Length == 0)
                    BatChartStatus.Text = "Not enough battery data yet.";
                return;
            }

            // Charging bands
            Windows.UI.Color chargeBand = ColorHelper.FromArgb(55, 0, 190, 170);
            for (int i = 0; i < batChart.Count; i++)
            {
                if (!batChart[i].Ac) continue;
                DateTime a = batChart[i].Time;
                DateTime b = i + 1 < batChart.Count ? batChart[i + 1].Time : batT1;
                double x1 = BatX(a, w), x2 = BatX(b, w);
                if (x2 - x1 < 1) continue;
                Rectangle r = new Rectangle();
                r.Width = x2 - x1;
                r.Height = h - BatTop - BatBottom;
                r.Fill = new SolidColorBrush(chargeBand);
                Canvas.SetLeft(r, x1);
                Canvas.SetTop(r, BatTop);
                BatChartCanvas.Children.Add(r);
            }

            // Area + line
            PointCollection line = new PointCollection();
            PointCollection fill = new PointCollection();
            double baseY = BatY(0, h);
            fill.Add(new Point(BatX(batChart[0].Time, w), baseY));
            foreach (BatterySample s in batChart)
            {
                Point p = new Point(BatX(s.Time, w), BatY(s.Percent, h));
                line.Add(p);
                fill.Add(p);
            }
            fill.Add(new Point(BatX(batChart[batChart.Count - 1].Time, w), baseY));

            Polygon area = new Polygon();
            area.Points = fill;
            area.Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(70, batteryColor.R, batteryColor.G, batteryColor.B));
            BatChartCanvas.Children.Add(area);

            Polyline pl = new Polyline();
            pl.Points = line;
            pl.Stroke = new SolidColorBrush(batteryColor);
            pl.StrokeThickness = 2;
            pl.StrokeLineJoin = PenLineJoin.Round;
            BatChartCanvas.Children.Add(pl);

            // Hover pieces (hidden until the pointer is over the chart)
            batHoverLine = MakeLine(0, BatTop, 0, h - BatBottom, ColorHelper.FromArgb(160, 255, 255, 255));
            batHoverLine.Visibility = Visibility.Collapsed;
            BatChartCanvas.Children.Add(batHoverLine);

            batHoverDot = new Ellipse();
            batHoverDot.Width = 9;
            batHoverDot.Height = 9;
            batHoverDot.Fill = new SolidColorBrush(batteryColor);
            batHoverDot.Stroke = new SolidColorBrush(Colors.White);
            batHoverDot.StrokeThickness = 1.5;
            batHoverDot.Visibility = Visibility.Collapsed;
            BatChartCanvas.Children.Add(batHoverDot);

            batTipText = new TextBlock();
            batTipText.FontSize = 12;
            batTip = new Border();
            batTip.Background = new SolidColorBrush(ColorHelper.FromArgb(240, 45, 45, 45));
            batTip.BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 90, 90, 90));
            batTip.BorderThickness = new Thickness(1);
            batTip.CornerRadius = new CornerRadius(4);
            batTip.Padding = new Thickness(8, 4, 8, 4);
            batTip.Child = batTipText;
            batTip.Visibility = Visibility.Collapsed;
            BatChartCanvas.Children.Add(batTip);
        }

        void BatChartHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            DrawBatteryChart();
        }

        void BatChartHost_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (batHoverLine == null || batChart.Count < 2) return;
            double w = BatChartHost.ActualWidth, h = BatChartHost.ActualHeight;
            double plotW = w - BatLeft - BatRight;
            if (plotW <= 0) return;

            Point p = e.GetCurrentPoint(BatChartHost).Position;
            double f = (p.X - BatLeft) / plotW;
            if (f < 0 || f > 1) { BatChartHost_PointerExited(sender, e); return; }

            DateTime t = batT0.AddSeconds(batSpanSec * f);
            DateTime first = batChart[0].Time, last = batChart[batChart.Count - 1].Time;
            if (t < first) t = first;
            if (t > last) t = last;

            // Find the two samples around t and interpolate.
            double pct = batChart[batChart.Count - 1].Percent;
            bool ac = batChart[batChart.Count - 1].Ac;
            for (int i = 0; i + 1 < batChart.Count; i++)
            {
                BatterySample a = batChart[i], b = batChart[i + 1];
                if (t >= a.Time && t <= b.Time)
                {
                    double span = (b.Time - a.Time).TotalSeconds;
                    double k = span <= 0 ? 0 : (t - a.Time).TotalSeconds / span;
                    pct = a.Percent + (b.Percent - a.Percent) * k;
                    ac = a.Ac;
                    break;
                }
            }

            double x = BatX(t, w), y = BatY(pct, h);
            batHoverLine.X1 = x; batHoverLine.X2 = x;
            batHoverLine.Visibility = Visibility.Visible;
            Canvas.SetLeft(batHoverDot, x - 4.5);
            Canvas.SetTop(batHoverDot, y - 4.5);
            batHoverDot.Visibility = Visibility.Visible;

            batTipText.Text = t.ToString("ddd h:mm tt") + "   " + pct.ToString("0") + "%" + (ac ? " (charging)" : "");
            batTip.Visibility = Visibility.Visible;
            batTip.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double tw = batTip.DesiredSize.Width, th = batTip.DesiredSize.Height;
            double tx = x + 12;
            if (tx + tw > w - 2) tx = x - 12 - tw;
            if (tx < 2) tx = 2;
            double ty = y - th - 10;
            if (ty < 2) ty = y + 12;
            Canvas.SetLeft(batTip, tx);
            Canvas.SetTop(batTip, ty);
        }

        void BatChartHost_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (batHoverLine != null) batHoverLine.Visibility = Visibility.Collapsed;
            if (batHoverDot != null) batHoverDot.Visibility = Visibility.Collapsed;
            if (batTip != null) batTip.Visibility = Visibility.Collapsed;
        }

        async void BatteryButton_Click(object sender, RoutedEventArgs e)
        {
            if (batteryMeasuring) return;
            batteryMeasuring = true;
            BatteryButton.IsEnabled = false;
            try
            {
                double sum = 0;
                int count = 0;
                double remainingMwh = double.NaN;

                for (int i = 0; i < BatteryMeasureSeconds; i++)
                {
                    double pct;
                    bool plugged, present;
                    BatteryInfo.ReadQuick(out pct, out plugged, out present);
                    if (plugged)
                    {
                        batteryTimeText = "Infinite (plugged in)";
                        batteryCalcTime = DateTime.Now;
                        return;
                    }

                    batteryTimeText = "Measuring... " + (BatteryMeasureSeconds - i) + " s";
                    BatteryInfo.Detail d = await Task.Run(() => BatteryInfo.ReadDetail());
                    if (d.RateMw.HasValue && d.RateMw.Value > 0) { sum += d.RateMw.Value; count++; }
                    if (d.RemainingMwh.HasValue) remainingMwh = d.RemainingMwh.Value;

                    await Task.Delay(1000);
                }

                if (count == 0 || double.IsNaN(remainingMwh))
                    batteryTimeText = "n/a (no drain reading)";
                else
                    batteryTimeText = "~" + FormatHours(remainingMwh / (sum / count));
                batteryCalcTime = DateTime.Now;
            }
            catch (Exception ex)
            {
                batteryTimeText = "n/a (" + ex.Message + ")";
            }
            finally
            {
                batteryMeasuring = false;
                BatteryButton.IsEnabled = true;
            }
        }

        // ---------------- Drag to rearrange tiles ----------------

        void NavList_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            PointerPoint pp = e.GetCurrentPoint(NavList);
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !pp.Properties.IsLeftButtonPressed) return;

            int n = NavList.Items.Count;
            double[] centers = new double[n];
            int hit = -1;
            for (int i = 0; i < n; i++)
            {
                ListViewItem it = NavList.Items[i] as ListViewItem;
                if (it == null) return;
                Rect r = it.TransformToVisual(NavList).TransformBounds(new Rect(0, 0, it.ActualWidth, it.ActualHeight));
                centers[i] = r.Y + r.Height / 2.0;
                if (pp.Position.Y >= r.Y && pp.Position.Y <= r.Y + r.Height) hit = i;
            }
            if (hit < 0) return;

            slotCenters = centers;
            dragSource = hit;
            dragTarget = hit;
            pressPoint = pp.Position;
            pressActive = true;
            dragActive = false;
        }

        void NavList_PointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (!pressActive) return;
            Point p = e.GetCurrentPoint(NavList).Position;

            if (!dragActive)
            {
                double dx = p.X - pressPoint.X, dy = p.Y - pressPoint.Y;
                if (dx * dx + dy * dy < DragStartDistance * DragStartDistance) return; // a normal click, do nothing

                dragActive = true;
                NavList.CapturePointer(e.Pointer);

                slotShift = new TranslateTransform[NavList.Items.Count];
                for (int i = 0; i < slotShift.Length; i++)
                {
                    slotShift[i] = new TranslateTransform();
                    ListViewItem it = (ListViewItem)NavList.Items[i];
                    it.RenderTransform = slotShift[i];
                }
                ListViewItem dragged = (ListViewItem)NavList.Items[dragSource];
                Canvas.SetZIndex(dragged, 10);
                dragged.Opacity = 0.85;
            }

            // The dragged tile follows the pointer (kept inside the list).
            double ty = p.Y - pressPoint.Y;
            double minTy = slotCenters[0] - slotCenters[dragSource];
            double maxTy = slotCenters[slotCenters.Length - 1] - slotCenters[dragSource];
            if (ty < minTy) ty = minTy;
            if (ty > maxTy) ty = maxTy;
            slotShift[dragSource].Y = ty;

            // Where will it end up? Count the OTHER tiles whose center is above the dragged tile's center.
            double centerNow = slotCenters[dragSource] + ty;
            int insertAt = 0;
            for (int i = 0; i < slotCenters.Length; i++)
                if (i != dragSource && slotCenters[i] < centerNow) insertAt++;

            if (insertAt != dragTarget)
            {
                // Order after the move: all other tiles in order, dragged tile inserted at insertAt.
                List<int> order = new List<int>();
                for (int i = 0; i < slotCenters.Length; i++)
                    if (i != dragSource) order.Add(i);
                order.Insert(insertAt, dragSource);

                // Preview: every other tile slides into the slot it will occupy.
                for (int k = 0; k < order.Count; k++)
                {
                    int item = order[k];
                    if (item == dragSource) continue;
                    slotShift[item].Y = slotCenters[k] - slotCenters[item];
                }
                dragTarget = insertAt;
            }

            e.Handled = true;
        }

        void NavList_PointerReleased(object sender, PointerRoutedEventArgs e)
        {
            EndDrag(true);
        }

        void NavList_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
        {
            EndDrag(false);
        }

        void EndDrag(bool commit)
        {
            if (!pressActive) return;

            bool wasDrag = dragActive;
            int src = dragSource, tgt = dragTarget;
            pressActive = false;
            dragActive = false;

            if (!wasDrag) return;

            for (int i = 0; i < NavList.Items.Count; i++)
            {
                ListViewItem it = NavList.Items[i] as ListViewItem;
                if (it == null) continue;
                it.RenderTransform = null;
                it.Opacity = 1.0;
                Canvas.SetZIndex(it, 0);
            }
            NavList.ReleasePointerCaptures();

            if (commit && tgt >= 0 && tgt != src) MoveItem(src, tgt);
        }

        // Moves the tile at position 'from' so it ends up at position 'to', keeping the current selection.
        void MoveItem(int from, int to)
        {
            object keep = NavList.SelectedItem;

            suppressSelection = true;
            try
            {
                object item = NavList.Items[from];
                NavList.Items.RemoveAt(from);
                NavList.Items.Insert(to, item);
                if (keep != null) NavList.SelectedItem = keep;
            }
            finally
            {
                suppressSelection = false;
            }
        }

        // ---------------------------------------------------------

        void GraphHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            DrawGrid();
            Redraw();
        }

        string HottestText()
        {
            if (double.IsNaN(hottestC)) return thermalError.Length > 0 ? thermalError : "n/a";
            return hottestC.ToString("0.0") + " \u00B0C";
        }

        void UpdateZoneGrid(List<KeyValuePair<string, double>> zones)
        {
            string key = "";
            foreach (KeyValuePair<string, double> z in zones) key += z.Key + ",";

            if (key != zoneKey)
            {
                zoneKey = key;
                ZoneGrid.Children.Clear();
                ZoneGrid.RowDefinitions.Clear();
                zoneValueBlocks.Clear();

                const int cols = 4;
                int rows = (zones.Count + cols - 1) / cols;
                for (int r = 0; r < rows; r++)
                {
                    RowDefinition rd = new RowDefinition();
                    rd.Height = GridLength.Auto;
                    ZoneGrid.RowDefinitions.Add(rd);
                }

                for (int i = 0; i < zones.Count; i++)
                {
                    StackPanel cell = new StackPanel();
                    cell.Orientation = Orientation.Horizontal;
                    cell.Spacing = 8;
                    cell.Margin = new Thickness(0, 2, 16, 2);

                    TextBlock n = new TextBlock();
                    n.Text = zones[i].Key;
                    n.Opacity = 0.7;
                    n.Width = 48;

                    TextBlock v = new TextBlock();

                    cell.Children.Add(n);
                    cell.Children.Add(v);
                    Grid.SetRow(cell, i / cols);
                    Grid.SetColumn(cell, i % cols);
                    ZoneGrid.Children.Add(cell);
                    zoneValueBlocks.Add(v);
                }
            }

            for (int i = 0; i < zones.Count && i < zoneValueBlocks.Count; i++)
                zoneValueBlocks[i].Text = zones[i].Value.ToString("0.0") + " \u00B0C";
        }

        void UpdateCpuStats()
        {
            CpuInfo.Snapshot s = cpuSnap;

            CpuUtil.Text = cpuNow.ToString("0") + "%";
            CpuSpeed.Text = double.IsNaN(s.SpeedGhz) ? "n/a" : s.SpeedGhz.ToString("0.00") + " GHz";
            CpuProcesses.Text = s.Processes >= 0 ? s.Processes.ToString() : "n/a";
            CpuThreads.Text = s.Threads >= 0 ? s.Threads.ToString() : "n/a";
            CpuHandles.Text = s.Handles >= 0 ? s.Handles.ToString() : "n/a";

            TimeSpan up = TimeSpan.FromMilliseconds(Environment.TickCount64);
            CpuUptime.Text = ((int)up.TotalDays) + ":" + up.Hours.ToString("00") + ":"
                             + up.Minutes.ToString("00") + ":" + up.Seconds.ToString("00");

            CpuLogical.Text = Environment.ProcessorCount.ToString();

            if (CpuInfo.StaticReady)
            {
                CpuBase.Text = double.IsNaN(CpuInfo.BaseGhz) ? "n/a" : CpuInfo.BaseGhz.ToString("0.00") + " GHz";
                CpuSockets.Text = CpuInfo.Sockets > 0 ? CpuInfo.Sockets.ToString() : "n/a";
                CpuCores.Text = CpuInfo.Cores > 0 ? CpuInfo.Cores.ToString() : "n/a";
                CpuVirt.Text = CpuInfo.Virtualization;
                CpuL1.Text = CacheText(CpuInfo.L1Bytes);
                CpuL2.Text = CacheText(CpuInfo.L2Bytes);

                bool hasL3 = CpuInfo.L3Bytes > 0;
                CpuL3Label.Visibility = hasL3 ? Visibility.Visible : Visibility.Collapsed;
                CpuL3.Visibility = hasL3 ? Visibility.Visible : Visibility.Collapsed;
                if (hasL3) CpuL3.Text = CacheText(CpuInfo.L3Bytes);
            }
            else
            {
                CpuBase.Text = "...";
                CpuSockets.Text = "...";
                CpuCores.Text = "...";
                CpuVirt.Text = "...";
                CpuL1.Text = "...";
                CpuL2.Text = "...";
            }
        }

        void UpdateMemoryStats()
        {
            MemInfo.Snapshot s = memSnap;

            MemInUse.Text = memUsedGb.ToString("0.0") + " GB (" + Sz(s.CompressedBytes) + ")";
            MemAvail.Text = Sz(memAvailGb * GiB);
            MemCached.Text = Sz(s.CachedBytes);
            MemPaged.Text = Sz(s.PagedPoolBytes);
            MemNonPaged.Text = Sz(s.NonPagedPoolBytes);

            if (MemInfo.HardwareReady)
            {
                MemSpeed.Text = MemInfo.SpeedMts > 0 ? MemInfo.SpeedMts + " MT/s" : "n/a";
                MemSlots.Text = MemInfo.SlotsTotal > 0 ? MemInfo.SlotsUsed + " of " + MemInfo.SlotsTotal : "n/a";
                MemForm.Text = MemInfo.FormFactor.Length > 0 ? MemInfo.FormFactor : "n/a";
                MemReserved.Text = MemInfo.InstalledBytes > 0
                    ? Sz(MemInfo.InstalledBytes - memTotalGb * GiB)
                    : "n/a";
            }
            else
            {
                MemSpeed.Text = "...";
                MemSlots.Text = "...";
                MemForm.Text = "...";
                MemReserved.Text = "...";
            }
        }

        void UpdateText()
        {
            ExtraText.Text = "";
            ExtraText.Visibility = (selected == PageFan || selected == PageGpu
                                    || selected == PageDisk || selected == PageWifi)
                                   ? Visibility.Visible : Visibility.Collapsed;
            ZoneScroll.Visibility = selected == PageTemps ? Visibility.Visible : Visibility.Collapsed;
            bool showRate = selected == PageFan || selected == PageTemps || selected == PageGpu
                            || selected == PageDisk || selected == PageWifi || selected == PageCpu || selected == PageMem;
            if (showRate) PlaceRateGroup();
            RateGroup.Visibility = showRate ? Visibility.Visible : Visibility.Collapsed;
            if (showRate && rateShownFor != selected) { rateShownFor = selected; UpdateRateSelection(false); }
            bool isBat = selected == PageBattery;
            DetailGrid.Visibility = isBat ? Visibility.Collapsed : Visibility.Visible;
            BatteryView.Visibility = isBat ? Visibility.Visible : Visibility.Collapsed;

            bool ownStats = selected == PageMem || selected == PageCpu;
            GenericStats.Visibility = ownStats ? Visibility.Collapsed : Visibility.Visible;
            MemStats.Visibility = selected == PageMem ? Visibility.Visible : Visibility.Collapsed;
            CpuStats.Visibility = selected == PageCpu ? Visibility.Visible : Visibility.Collapsed;

            if (selected == PageCpu)
            {
                TitleText.Text = "CPU";
                SubtitleText.Text = cpuName;
                CaptionText.Text = "% Utilization over 60 seconds";
                UpdateCpuStats();
            }
            else if (selected == PageMem)
            {
                TitleText.Text = "Memory";
                if (MemInfo.HardwareReady && MemInfo.InstalledBytes > 0)
                    SubtitleText.Text = (MemInfo.InstalledBytes / GiB).ToString("0.0") + " GB"
                                        + (MemInfo.TypeName.Length > 0 ? " " + MemInfo.TypeName : "");
                else
                    SubtitleText.Text = memTotalGb.ToString("0.0") + " GB";
                CaptionText.Text = "Memory usage over 60 seconds";
                UpdateMemoryStats();
            }
            else if (selected == PageGpu)
            {
                TitleText.Text = "GPU";
                SubtitleText.Text = gpuName;
                CaptionText.Text = "% Utilization over 60 seconds"
                                   + (gpuEngine.Length > 0 ? " (busiest engine: " + gpuEngine + ")" : "");
                Label1.Text = "Utilization";
                Value1.Text = gpuPct.ToString("0") + "%";
                Label2.Text = "Shared memory in use";
                Value2.Text = gpuSharedGb.ToString("0.0") + " GB";
                Label3.Text = "Dedicated memory in use";
                Value3.Text = gpuDedicatedGb.ToString("0.0") + " GB";
                if (gpuError.Length > 0) ExtraText.Text = "GPU counter problem: " + gpuError;
            }
            else if (selected == PageFan)
            {
                TitleText.Text = "Fan";
                SubtitleText.Text = "Surface fan (read-only)";
                CaptionText.Text = "Fan speed over 60 seconds (graph scale 0 - 6000 RPM)";
                Label1.Text = "Speed";
                Value1.Text = fanOk ? fanRpm + " RPM" : "n/a";
                Label2.Text = "Hottest sensor";
                Value2.Text = HottestText();
                Label3.Text = "Fan status";
                Value3.Text = fanStatus;
                if (!fanOk && fanStatus.Contains("error 5"))
                    ExtraText.Text = "Access denied: Windows only lets this app talk to the fan interface when it runs as administrator.";
            }
            else if (selected == PageTemps)
            {
                TitleText.Text = "Temps";
                SubtitleText.Text = "SoC thermal sensors";
                CaptionText.Text = "Hottest sensor over 60 seconds (graph scale 20 - 100 \u00B0C)";
                Label1.Text = "Hottest (" + hottestName + ")";
                Value1.Text = HottestText();
                Label2.Text = "Coolest";
                Value2.Text = double.IsNaN(coolestC) ? "n/a" : coolestC.ToString("0.0") + " \u00B0C";
                Label3.Text = "Sensors";
                Value3.Text = zoneList.Count.ToString();
                UpdateZoneGrid(zoneList);
            }
            else if (selected == PageDisk)
            {
                TitleText.Text = "Disk";
                SubtitleText.Text = "All physical disks";
                CaptionText.Text = "% Active time over 60 seconds";
                Label1.Text = "Active time";
                Value1.Text = diskPct.ToString("0") + "%";
                Label2.Text = "Read speed";
                Value2.Text = ByteRate(diskReadBps);
                Label3.Text = "Write speed";
                Value3.Text = ByteRate(diskWriteBps);
                if (diskError.Length > 0) ExtraText.Text = "Disk counter problem: " + diskError;
            }
            else if (selected == PageWifi)
            {
                TitleText.Text = "Wi-Fi";
                SubtitleText.Text = wifiName;
                CaptionText.Text = "Throughput over 60 seconds (graph scale 0 - " + MbpsText(wifiScale)
                                   + ", midline " + MbpsText(wifiScale / 2.0) + ")";
                Label1.Text = "Send";
                Value1.Text = BitRate(wifiSendBps);
                Label2.Text = "Receive";
                Value2.Text = BitRate(wifiRecvBps);
                Label3.Text = "Link speed";
                Value3.Text = wifiLinkBps > 0 ? BitRate(wifiLinkBps) : "n/a";
                if (wifiError.Length > 0) ExtraText.Text = "Wi-Fi: " + wifiError;
            }
            else
            {
                if (!batLoaded && !batLoading) LoadBatteryData();
                BatChargeValue.Text = batteryPresent
                    ? batteryPct.ToString("0") + "%" + (batteryPlugged ? " (plugged in)" : "")
                    : "n/a";
                BatHealthValue.Text = double.IsNaN(batteryHealth) ? "n/a" : batteryHealth.ToString("0") + "%";
                BatCapacityValue.Text = batteryCapacityText;
                BatTimeValue.Text = batteryTimeText;

                if (batteryMeasuring)
                    BatteryNote.Text = "";
                else if (batteryCalcTime == DateTime.MinValue)
                    BatteryNote.Text = "Averages the drain over " + BatteryMeasureSeconds + " seconds while unplugged";
                else
                    BatteryNote.Text = "Calculated " + AgoText(batteryCalcTime);
            }
        }

        void DrawGrid()
        {
            double w = GraphHost.ActualWidth, h = GraphHost.ActualHeight;
            GridLines.Children.Clear();
            if (w <= 0 || h <= 0) return;
            Windows.UI.Color gridColor = ColorHelper.FromArgb(50, 128, 128, 128);

            for (int i = 1; i < 4; i++)
            {
                double y = h * i / 4.0;
                GridLines.Children.Add(MakeLine(0, y, w, y, gridColor));
            }
            for (int i = 1; i < 10; i++)
            {
                double x = w * i / 10.0;
                GridLines.Children.Add(MakeLine(x, 0, x, h, gridColor));
            }
        }

        static Line MakeLine(double x1, double y1, double x2, double y2, Windows.UI.Color c)
        {
            Line l = new Line();
            l.X1 = x1; l.Y1 = y1; l.X2 = x2; l.Y2 = y2;
            l.Stroke = new SolidColorBrush(c);
            l.StrokeThickness = 1;
            return l;
        }

        void Redraw()
        {
            double w = GraphHost.ActualWidth, h = GraphHost.ActualHeight;
            if (w <= 2 || h <= 2) return;

            double[] data = null;
            List<(long Ms, double Value)> trace = null;   // the polled graphs are drawn by time
            Windows.UI.Color c;
            if (selected == PageCpu) { trace = cpuTrace; c = cpuColor; }
            else if (selected == PageMem) { trace = memTrace; c = memColor; }
            else if (selected == PageGpu) { trace = gpuTrace; c = gpuColor; }
            else if (selected == PageFan) { trace = fanTrace; c = fanColor; }
            else if (selected == PageTemps) { trace = tempTrace; c = tempColor; }
            else if (selected == PageDisk) { trace = diskTrace; c = diskColor; }
            else if (selected == PageWifi) { trace = wifiTrace; c = wifiColor; }
            else { data = batteryHistory; c = batteryColor; }

            // The brushes and point lists are made once and reused: no new objects are created while the graph runs.
            if (redrawLine == null)
            {
                redrawBorder = new SolidColorBrush(c);
                redrawStroke = new SolidColorBrush(c);
                redrawFill = new SolidColorBrush(Windows.UI.Color.FromArgb(70, c.R, c.G, c.B));
                GraphBorder.BorderBrush = redrawBorder;
                LineShape.Stroke = redrawStroke;
                FillShape.Fill = redrawFill;

                redrawLine = new PointCollection();
                redrawArea = new PointCollection();
                LineShape.Points = redrawLine;
                FillShape.Points = redrawArea;
                redrawColor = c;
            }
            else if (!redrawColor.Equals(c))
            {
                redrawBorder.Color = c;
                redrawStroke.Color = c;
                redrawFill.Color = Windows.UI.Color.FromArgb(70, c.R, c.G, c.B);
                redrawColor = c;
            }

            // graphs have different point counts, so match the lists to this one
            int count = trace != null ? trace.Count : data.Length;
            while (redrawLine.Count < count) redrawLine.Add(new Point(0, 0));
            while (redrawLine.Count > count) redrawLine.RemoveAt(redrawLine.Count - 1);
            while (redrawArea.Count < count + 2) redrawArea.Add(new Point(0, 0));
            while (redrawArea.Count > count + 2) redrawArea.RemoveAt(redrawArea.Count - 1);

            redrawArea[0] = new Point(0, h);
            for (int i = 0; i < count; i++)
            {
                double x, v;
                if (trace == null)
                {
                    x = w * i / (count - 1);
                    v = data[i];
                }
                else
                {
                    long newest = trace[count - 1].Ms;
                    x = w * (1.0 - (newest - trace[i].Ms) / 60000.0);
                    v = trace[i].Value;
                    if (x < 0)   // older than 60 seconds: cut the line at the left edge
                    {
                        double nextX = w * (1.0 - (newest - trace[i + 1].Ms) / 60000.0);
                        if (nextX > x) v += (trace[i + 1].Value - v) * -x / (nextX - x);
                        x = 0;
                    }
                }
                if (selected == PageWifi) v = Math.Min(100.0, v / wifiScale * 100.0);   // stored in Mbps
                Point p = new Point(x, (h - 1) - v / 100.0 * (h - 2));
                redrawLine[i] = p;
                redrawArea[i + 1] = p;
            }
            redrawArea[count + 1] = new Point(w, h);
        }

        PointCollection redrawLine, redrawArea;
        SolidColorBrush redrawBorder, redrawStroke, redrawFill;
        Windows.UI.Color redrawColor;
    }
}