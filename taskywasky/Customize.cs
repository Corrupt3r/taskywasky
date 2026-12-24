using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Win32;

namespace taskywasky
{
    // Saved choices of the Customizations tab: %LOCALAPPDATA%\taskywasky\customize.txt (one "name=value" per line).
    static class CustomSettings
    {
        public static bool Dark;              // dark title bars on
        public static bool Thick;             // thicker title bars on
        public static int Px = 30;            // chosen title bar height in pixels (Windows default is 22)
        public static bool OrigSaved;         // the original CaptionHeight has been saved (so it can be restored)
        public static string Orig = "none";   // the original CaptionHeight text, or "none" if the value did not exist
        public static bool Match;             // "match windowed and maximized" on (only for the listed apps)
        public static readonly List<string> Apps = new List<string>();   // program names (like wotblitz.exe) the "match" setting applies to
        public static bool OrigPaddedSaved;   // the original padded border has been saved
        public static int OrigPadded = 4;     // the original padded border in pixels at 100% scaling (Windows default: 4)

        public static bool Listed(string exe)
        {
            return Apps.Exists(a => string.Equals(a, exe, StringComparison.OrdinalIgnoreCase));
        }

        static string FilePath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "customize.txt");
        }

        public static void Load()
        {
            try
            {
                string p = FilePath();
                if (!File.Exists(p)) return;
                foreach (string line in File.ReadAllLines(p))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i), v = line.Substring(i + 1);
                    int n;
                    switch (k)
                    {
                        case "dark": Dark = v == "1"; break;
                        case "thick": Thick = v == "1"; break;
                        case "px": if (int.TryParse(v, out n) && n >= 22 && n <= 40) Px = n; break;
                        case "origSaved": OrigSaved = v == "1"; break;
                        case "orig": Orig = v; break;
                        case "match": Match = v == "1"; break;
                        case "app": if (v.Length > 0 && !Listed(v)) Apps.Add(v.ToLowerInvariant()); break;
                        case "origPaddedSaved": OrigPaddedSaved = v == "1"; break;
                        case "origPadded": if (int.TryParse(v, out n) && n >= 0 && n <= 20) OrigPadded = n; break;
                    }
                }
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                File.WriteAllText(FilePath(),
                    "dark=" + (Dark ? "1" : "0") + "\n" +
                    "thick=" + (Thick ? "1" : "0") + "\n" +
                    "px=" + Px + "\n" +
                    "origSaved=" + (OrigSaved ? "1" : "0") + "\n" +
                    "orig=" + Orig + "\n" +
                    "match=" + (Match ? "1" : "0") + "\n" +
                    "origPaddedSaved=" + (OrigPaddedSaved ? "1" : "0") + "\n" +
                    "origPadded=" + OrigPadded + "\n" +
                    string.Concat(Apps.ConvertAll(a => "app=" + a + "\n")));
            }
            catch { }
        }
    }

    // The Windows title bar height. Changed the way the old "Window Color and Appearance" window did it
    // (SystemParametersInfo), so Windows applies it at once and also saves it in
    // HKCU\Control Panel\Desktop\WindowMetrics\CaptionHeight (text, in twips: -15 per pixel; default -330 = 22 px).
    // Needs no administrator rights (it is the user's own setting).
    static class CaptionMetrics
    {
        const string Key = @"Control Panel\Desktop\WindowMetrics";
        public const int DefaultPx = 22;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct LOGFONT
        {
            public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
            public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct NONCLIENTMETRICS
        {
            public int cbSize, iBorderWidth, iScrollWidth, iScrollHeight, iCaptionWidth, iCaptionHeight;
            public LOGFONT lfCaptionFont;
            public int iSmCaptionWidth, iSmCaptionHeight;
            public LOGFONT lfSmCaptionFont;
            public int iMenuWidth, iMenuHeight;
            public LOGFONT lfMenuFont, lfStatusFont, lfMessageFont;
            public int iPaddedBorderWidth;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SystemParametersInfo(uint action, uint param, ref NONCLIENTMETRICS ncm, uint winIni);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();

        public static string Current()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                {
                    object v = k == null ? null : k.GetValue("CaptionHeight");
                    return v == null ? "none" : Convert.ToString(v);
                }
            }
            catch { return "none"; }
        }

        // The saved text ("-330", or "none") as a height in pixels at 100% scaling.
        public static int PxOf(string text)
        {
            int v;
            if (text == null || !int.TryParse(text, out v) || v >= 0) return DefaultPx;
            return Math.Max(10, Math.Min(100, (int)Math.Round(-v / 15.0)));
        }

        // Writes the registry value only (Windows reads it again at the next sign-in). Returns "" on success, otherwise the reason.
        public static string Set(string text) { return SetValue("CaptionHeight", text); }

        static string SetValue(string name, string text)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key))
                {
                    if (text == "none") k.DeleteValue(name, false);
                    else k.SetValue(name, text, RegistryValueKind.String);
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // The extra top/side border Windows adds around windowed windows, in pixels at 100% scaling (default 4).
        public static int CurrentPaddedPx()
        {
            try
            {
                NONCLIENTMETRICS m = new NONCLIENTMETRICS();
                m.cbSize = Marshal.SizeOf(typeof(NONCLIENTMETRICS));
                if (!SystemParametersInfo(0x29, (uint)m.cbSize, ref m, 0)) return 4;
                return Math.Max(0, (int)Math.Round(m.iPaddedBorderWidth * 96.0 / GetDpiForSystem()));
            }
            catch { return 4; }
        }

        // Sets the padded border (pixels at 100% scaling). Returns "" on success, otherwise the reason.
        public static string ApplyPadded(int px, out bool live)
        {
            live = ApplyLive(null, px);
            if (live) return "";
            return SetValue("PaddedBorderWidth", (-15 * px).ToString());
        }

        // Asks Windows to change the title bar height now (it also saves it and tells every window).
        // A null value is left as it is.
        static bool ApplyLive(int? captionPx, int? paddedPx)
        {
            try
            {
                NONCLIENTMETRICS m = new NONCLIENTMETRICS();
                m.cbSize = Marshal.SizeOf(typeof(NONCLIENTMETRICS));
                if (!SystemParametersInfo(0x29, (uint)m.cbSize, ref m, 0)) return false;       // SPI_GETNONCLIENTMETRICS
                double scale = GetDpiForSystem() / 96.0;
                if (captionPx.HasValue) m.iCaptionHeight = (int)Math.Round(captionPx.Value * scale);
                if (paddedPx.HasValue) m.iPaddedBorderWidth = (int)Math.Round(paddedPx.Value * scale);
                return SystemParametersInfo(0x2A, (uint)m.cbSize, ref m, 0x3);                  // SPI_SETNONCLIENTMETRICS, save + broadcast
            }
            catch { return false; }
        }

        // Sets the height (pixels at 100% scaling). live = Windows applied it right away; otherwise only the registry
        // was written and it applies at the next sign-in. Returns "" on success, otherwise the reason.
        public static string Apply(int px, out bool live)
        {
            live = ApplyLive(px, null);
            if (live) return "";
            return Set((-15 * px).ToString());
        }

        // Puts the original value back (the text saved before the first change).
        public static string Restore(string orig, out bool live)
        {
            live = ApplyLive(PxOf(orig), null);
            if (live) return orig == "none" ? Set("none") : "";    // no value originally: remove the one Windows just wrote
            return Set(orig);
        }
    }

    // Per-window changes to other apps' windows (no code is injected into the other apps):
    //  * dark: black title bar with white text, through the DWM window attributes (Windows 11), for every window.
    //  * match: for the listed programs only, the window's resize border (WS_THICKFRAME) is taken off, so the windowed title bar
    //    is as thin as the maximized one. Those windows can't be resized by dragging until it is turned Off.
    // Works on the window itself, so it does not matter whether the app is ARM64 or x64 (emulated).
    // Windows of programs that run as administrator can only be changed while taskywasky also runs as administrator.
    static class TitleBars
    {
        const int DwmDarkMode = 20, DwmCaptionColor = 35, DwmTextColor = 36;
        const uint EventObjectShow = 0x8002, SkipOwnProcess = 0x2;
        const int GwlStyle = -16;
        const int WsCaption = 0x00C00000, WsThickFrame = 0x00040000;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);

        delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr hwnd, int index, int value);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref uint size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

        static bool darkOn, matchOn;
        static IntPtr hook = IntPtr.Zero;
        static WinEventProc hookProc;      // kept in a field so the garbage collector cannot free it while Windows still calls it
        // window -> its original { dark mode, caption color, text color }, so it can be put back
        static readonly Dictionary<IntPtr, int[]> darkOriginal = new Dictionary<IntPtr, int[]>();
        // window -> its original style, for the windows whose resize border was taken off
        static readonly Dictionary<IntPtr, int> styleOriginal = new Dictionary<IntPtr, int>();

        // ---- switches ----
        public static void SetDark(bool on)
        {
            darkOn = on;
            if (on) Each(ApplyDark);
            else
            {
                foreach (KeyValuePair<IntPtr, int[]> kv in darkOriginal)
                {
                    if (!IsWindow(kv.Key)) continue;
                    int d = kv.Value[0], c = kv.Value[1], t = kv.Value[2];
                    DwmSetWindowAttribute(kv.Key, DwmDarkMode, ref d, 4);
                    DwmSetWindowAttribute(kv.Key, DwmCaptionColor, ref c, 4);
                    DwmSetWindowAttribute(kv.Key, DwmTextColor, ref t, 4);
                }
                darkOriginal.Clear();
            }
            EnsureHook();
        }

        public static void SetMatch(bool on)
        {
            matchOn = on;
            if (on) Each(ApplyFrame);
            else RestoreFrames(false);
            EnsureHook();
        }

        // The list of programs changed: take the border off newly listed windows, put it back on windows no longer listed.
        public static void AppsChanged()
        {
            if (!matchOn) return;
            RestoreFrames(true);
            Each(ApplyFrame);
        }

        static void RestoreFrames(bool onlyUnlisted)
        {
            List<IntPtr> done = new List<IntPtr>();
            foreach (KeyValuePair<IntPtr, int> kv in styleOriginal)
            {
                if (!IsWindow(kv.Key)) { done.Add(kv.Key); continue; }
                if (onlyUnlisted && CustomSettings.Listed(ExeOf(kv.Key))) continue;
                SetWindowLong(kv.Key, GwlStyle, GetWindowLong(kv.Key, GwlStyle) | (kv.Value & WsThickFrame));
                SetWindowPos(kv.Key, IntPtr.Zero, 0, 0, 0, 0, 0x37);   // no size / move / z-order / activate, but redraw the frame
                done.Add(kv.Key);
            }
            foreach (IntPtr h in done) styleOriginal.Remove(h);
        }

        static void EnsureHook()
        {
            bool need = darkOn || matchOn;
            if (need && hook == IntPtr.Zero)
            {
                hookProc = OnEvent;                                 // every window that is shown from now on
                hook = SetWinEventHook(EventObjectShow, EventObjectShow, IntPtr.Zero, hookProc, 0, 0, SkipOwnProcess);
            }
            else if (!need && hook != IntPtr.Zero)
            {
                UnhookWinEvent(hook);
                hook = IntPtr.Zero;
                hookProc = null;
            }
        }

        static void OnEvent(IntPtr hk, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != 0 || idChild != 0 || hwnd == IntPtr.Zero) return;   // only the window itself
            if (GetAncestor(hwnd, 2) != hwnd) return;                           // only top-level windows
            if (darkOn) ApplyDark(hwnd);
            if (matchOn) ApplyFrame(hwnd);
        }

        // Runs the action for every window that is open now.
        static void Each(Action<IntPtr> action)
        {
            EnumProc proc = delegate (IntPtr h, IntPtr l) { action(h); return true; };
            EnumWindows(proc, IntPtr.Zero);
            GC.KeepAlive(proc);
        }

        // ---- looking at windows ----
        static bool Skipped(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(128);
            GetClassName(h, sb, sb.Capacity);
            string cls = sb.ToString();
            // Store (UWP) apps draw their own title bar; File Explorer draws its tabs inside the title bar, so a black caption doesn't match it
            if (cls == "ApplicationFrameWindow" || cls == "Windows.UI.Core.CoreWindow" || cls == "CabinetWClass") return true;
            // Task Manager draws its own title bar (search box, Mica): the black caption only covers a strip of it and clashes with the gray
            return string.Equals(ExeOf(h), "taskmgr.exe", StringComparison.OrdinalIgnoreCase);
        }

        static bool Own(IntPtr h)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            return pid == (uint)Environment.ProcessId;     // taskywasky draws its own title bar
        }

        // The program name of the window's process, like "wotblitz.exe" ("" if Windows doesn't allow looking).
        static string ExeOf(IntPtr h)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            IntPtr p = OpenProcess(0x1000, false, pid);     // PROCESS_QUERY_LIMITED_INFORMATION
            if (p == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                uint n = (uint)sb.Capacity;
                return QueryFullProcessImageName(p, 0, sb, ref n) ? Path.GetFileName(sb.ToString()) : "";
            }
            finally { CloseHandle(p); }
        }

        // The windows open now that have a normal title bar: { program name, window title }, one per program, not yet listed.
        public static List<string[]> OpenWindows()
        {
            List<string[]> list = new List<string[]>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Each(delegate (IntPtr h)
            {
                try
                {
                    if (!IsWindowVisible(h) || (GetWindowLong(h, GwlStyle) & WsCaption) != WsCaption) return;
                    if (Own(h) || Skipped(h)) return;
                    string exe = ExeOf(h);
                    if (exe.Length == 0 || CustomSettings.Listed(exe) || !seen.Add(exe)) return;
                    StringBuilder t = new StringBuilder(256);
                    GetWindowText(h, t, t.Capacity);
                    list.Add(new string[] { exe.ToLowerInvariant(), t.ToString() });
                }
                catch { }
            });
            list.Sort((x, y) => string.Compare(x[0], y[0], StringComparison.OrdinalIgnoreCase));
            return list;
        }

        // ---- the two changes ----
        static void ApplyDark(IntPtr h)
        {
            try
            {
                if (darkOriginal.ContainsKey(h)) return;                                  // already done
                if (!IsWindowVisible(h)) return;
                if ((GetWindowLong(h, GwlStyle) & WsCaption) != WsCaption) return;       // no normal title bar
                if (Own(h) || Skipped(h)) return;

                int dark, cap, txt;
                if (DwmGetWindowAttribute(h, DwmDarkMode, out dark, 4) != 0) dark = 0;
                if (DwmGetWindowAttribute(h, DwmCaptionColor, out cap, 4) != 0) cap = -1;   // -1 = Windows' own color
                if (DwmGetWindowAttribute(h, DwmTextColor, out txt, 4) != 0) txt = -1;

                int one = 1, black = 0x000000, white = 0xFFFFFF;                            // colors are 0x00BBGGRR
                if (DwmSetWindowAttribute(h, DwmDarkMode, ref one, 4) != 0) return;         // not supported / not allowed: leave it alone
                DwmSetWindowAttribute(h, DwmCaptionColor, ref black, 4);
                DwmSetWindowAttribute(h, DwmTextColor, ref white, 4);

                if (darkOriginal.Count > 0 && darkOriginal.Count % 64 == 0) Prune();
                darkOriginal[h] = new int[] { dark, cap, txt };
            }
            catch { }
        }

        static void ApplyFrame(IntPtr h)
        {
            try
            {
                if (styleOriginal.ContainsKey(h)) return;
                if (!IsWindowVisible(h)) return;
                int style = GetWindowLong(h, GwlStyle);
                if ((style & WsCaption) != WsCaption || (style & WsThickFrame) == 0) return;   // no title bar, or no resize border to take off
                if (Own(h) || Skipped(h)) return;
                if (!CustomSettings.Listed(ExeOf(h))) return;                                    // only the listed programs

                SetWindowLong(h, GwlStyle, style & ~WsThickFrame);
                SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x37);
                if (styleOriginal.Count > 0 && styleOriginal.Count % 64 == 0) Prune();
                styleOriginal[h] = style;
            }
            catch { }
        }

        static void Prune()
        {
            List<IntPtr> dead = new List<IntPtr>();
            foreach (IntPtr h in darkOriginal.Keys) if (!IsWindow(h)) dead.Add(h);
            foreach (IntPtr h in dead) darkOriginal.Remove(h);
            dead.Clear();
            foreach (IntPtr h in styleOriginal.Keys) if (!IsWindow(h)) dead.Add(h);
            foreach (IntPtr h in dead) styleOriginal.Remove(h);
        }
    }

    // Customizations tab.
    public sealed partial class MainWindow
    {
        bool customLoading = true;   // true until CustomizeStart() has run: ignores the slider events fired while the page is being built
        DispatcherTimer thickTimer;  // waits for the slider to stop moving before asking Windows to change the height

        // Called once when the window is created: show the saved choices, and start the title bar styling if it was on.
        void CustomizeStart()
        {
            customLoading = true;
            CustomSettings.Load();
            ThickSlider.Value = CustomSettings.Px;
            ThickValueText.Text = CustomSettings.Px + " px  (Windows default: 22 px)";
            MoveThumb(DarkToggle, CustomSettings.Dark, false);
            MoveThumb(ThickToggle, CustomSettings.Thick, false);
            MoveThumb(MatchToggle, CustomSettings.Match, false);
            customLoading = false;

            // The first version of "match" changed a Windows setting for every app. If that is still in place, put it back.
            if (CustomSettings.OrigPaddedSaved)
            {
                bool l;
                if (CaptionMetrics.ApplyPadded(CustomSettings.OrigPadded, out l).Length == 0)
                {
                    CustomSettings.OrigPaddedSaved = false;
                    CustomSettings.Save();
                }
            }

            BuildWhitelist();
            if (CustomSettings.Dark) TitleBars.SetDark(true);
            if (CustomSettings.Match) TitleBars.SetMatch(true);
        }

        // Changing the title bar height makes Windows re-lay-out every window, and taskywasky's own window can come out
        // taller than before. A moment later it is put back to the size it had.
        async void KeepSizeAfterChange(Windows.Graphics.SizeInt32 before)
        {
            await System.Threading.Tasks.Task.Delay(400);
            try
            {
                Microsoft.UI.Windowing.OverlappedPresenter p = AppWindow.Presenter as Microsoft.UI.Windowing.OverlappedPresenter;
                if (p != null && p.State != Microsoft.UI.Windowing.OverlappedPresenterState.Restored) return;   // maximized / minimized: leave it
                Windows.Graphics.SizeInt32 now = AppWindow.Size;
                if (now.Width != before.Width || now.Height != before.Height) AppWindow.Resize(before);
            }
            catch { }
        }

        static string ThickDone(bool live)
        {
            return live ? "Applied. If an app didn't change, close and reopen it."
                        : "Saved, but Windows didn't apply it live: sign out and back in to apply.";
        }

        // Click on an Off | On switch: the half you click is the state you get.
        void CustomToggle_Tapped(object sender, TappedRoutedEventArgs e)
        {
            Border tg = sender as Border;
            if (tg == null) return;
            bool want = e.GetPosition(tg).X >= tg.ActualWidth / 2;
            string which = tg.Tag as string;

            if (which == "dark")
            {
                if (want == CustomSettings.Dark) return;
                TitleBars.SetDark(want);
                CustomSettings.Dark = want;
                CustomSettings.Save();
                MoveThumb(tg, want, true);
                CustomStatus.Text = want ? "Dark title bars are on" : "Dark title bars are off";
                return;
            }

            if (which == "match")
            {
                if (want == CustomSettings.Match) return;
                CustomSettings.Match = want;
                CustomSettings.Save();
                TitleBars.SetMatch(want);
                MoveThumb(tg, want, true);
                CustomStatus.Text = !want ? "Match is off: the windows were put back"
                                  : CustomSettings.Apps.Count == 0 ? "Match is on, but no apps are listed yet"
                                  : "Match is on for the listed apps";
                return;
            }

            if (which == "thick")
            {
                if (want == CustomSettings.Thick) return;
                string err;
                bool live;
                Windows.Graphics.SizeInt32 before = AppWindow.Size;
                if (want)
                {
                    if (!CustomSettings.OrigSaved)            // remember the original value first, so Off can restore it
                    {
                        CustomSettings.Orig = CaptionMetrics.Current();
                        CustomSettings.OrigSaved = true;
                        CustomSettings.Save();
                    }
                    err = CaptionMetrics.Apply(CustomSettings.Px, out live);
                    if (err.Length > 0) { CustomSettings.OrigSaved = false; CustomSettings.Save(); }
                }
                else
                {
                    err = CaptionMetrics.Restore(CustomSettings.Orig, out live);
                    if (err.Length == 0) CustomSettings.OrigSaved = false;
                }
                KeepSizeAfterChange(before);
                if (err.Length > 0) { CustomStatus.Text = "Couldn't change it: " + err; return; }

                CustomSettings.Thick = want;
                CustomSettings.Save();
                MoveThumb(tg, want, true);
                CustomStatus.Text = ThickDone(live);
            }
        }

        void ThickSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
        {
            if (customLoading || ThickSlider == null || ThickValueText == null) return;
            int px = (int)Math.Round(ThickSlider.Value);
            ThickValueText.Text = px + " px  (Windows default: 22 px)";
            CustomSettings.Px = px;
            CustomSettings.Save();
            if (!CustomSettings.Thick) return;               // not applied while the switch is Off
            if (thickTimer == null)
            {
                thickTimer = new DispatcherTimer();
                thickTimer.Interval = TimeSpan.FromMilliseconds(400);
                thickTimer.Tick += ThickTimer_Tick;
            }
            thickTimer.Stop();
            thickTimer.Start();                              // applied 0.4 s after the slider stops
        }

        void ThickTimer_Tick(object sender, object e)
        {
            thickTimer.Stop();
            if (!CustomSettings.Thick) return;
            bool live;
            Windows.Graphics.SizeInt32 before = AppWindow.Size;
            string err = CaptionMetrics.Apply(CustomSettings.Px, out live);
            KeepSizeAfterChange(before);
            CustomStatus.Text = err.Length > 0 ? "Couldn't change it: " + err : ThickDone(live);
        }

        // ---- the list of apps "match" applies to ----
        void BuildWhitelist()
        {
            WhitelistPanel.Children.Clear();
            if (CustomSettings.Apps.Count == 0)
            {
                TextBlock none = new TextBlock();
                none.Text = "No apps listed yet: nothing is changed.";
                none.FontSize = 12;
                none.Opacity = 0.6;
                WhitelistPanel.Children.Add(none);
                return;
            }
            foreach (string app in CustomSettings.Apps)
            {
                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                TextBlock name = new TextBlock();
                name.Text = app;
                name.FontSize = 13;
                name.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(name);

                Button rm = new Button();
                FontIcon bin = new FontIcon();
                bin.Glyph = "\uE74D";
                bin.FontSize = 12;
                rm.Content = bin;
                rm.Width = 32;
                rm.Height = 28;
                rm.Padding = new Thickness(0);
                rm.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
                rm.BorderThickness = new Thickness(0);
                rm.Tag = app;
                ToolTipService.SetToolTip(rm, "Remove from the list");
                rm.Click += WhitelistRemove_Click;
                Grid.SetColumn(rm, 1);
                g.Children.Add(rm);

                WhitelistPanel.Children.Add(g);
            }
        }

        void AddToWhitelist(string exe)
        {
            if (string.IsNullOrWhiteSpace(exe)) return;
            exe = exe.Trim().ToLowerInvariant();
            if (CustomSettings.Listed(exe)) { CustomStatus.Text = exe + " is already in the list"; return; }
            CustomSettings.Apps.Add(exe);
            CustomSettings.Save();
            BuildWhitelist();
            TitleBars.AppsChanged();
            CustomStatus.Text = "Added " + exe + (CustomSettings.Match ? "" : " (the Match switch is Off)");
        }

        void WhitelistRemove_Click(object sender, RoutedEventArgs e)
        {
            Button b = sender as Button;
            string exe = b == null ? null : b.Tag as string;
            if (exe == null) return;
            CustomSettings.Apps.RemoveAll(a => string.Equals(a, exe, StringComparison.OrdinalIgnoreCase));
            CustomSettings.Save();
            BuildWhitelist();
            TitleBars.AppsChanged();
            CustomStatus.Text = "Removed " + exe;
        }

        // "Browse for an .exe": the normal Windows Open window.
        void WhitelistBrowse_Click(object sender, RoutedEventArgs e)
        {
            string file = PickExe("Choose the program to add to the list", "Programs (*.exe)\0*.exe\0All files (*.*)\0*.*\0");
            if (string.IsNullOrEmpty(file)) return;
            AddToWhitelist(Path.GetFileName(file));
        }

        // "Add from open windows": tick the apps that are open right now.
        async void WhitelistOpen_Click(object sender, RoutedEventArgs e)
        {
            List<string[]> open = TitleBars.OpenWindows();
            if (open.Count == 0) { CustomStatus.Text = "No other open windows to add"; return; }

            ListView lv = new ListView();
            lv.SelectionMode = ListViewSelectionMode.Multiple;
            lv.MaxHeight = 360;
            foreach (string[] w in open)
            {
                ListViewItem item = new ListViewItem();
                item.Content = w[0] + (w[1].Length > 0 ? "   -   " + w[1] : "");
                item.Tag = w[0];
                lv.Items.Add(item);
            }

            ContentDialog dlg = new ContentDialog();
            dlg.XamlRoot = this.Content.XamlRoot;
            dlg.Title = "Add open apps";
            dlg.Content = lv;
            dlg.PrimaryButtonText = "Add";
            dlg.CloseButtonText = "Cancel";
            dlg.DefaultButton = ContentDialogButton.Primary;
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            foreach (object o in lv.SelectedItems)
            {
                ListViewItem item = o as ListViewItem;
                if (item != null) AddToWhitelist(item.Tag as string);
            }
        }
    }
}