using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace taskywasky
{
    // Processes tab. Only reads anything while the tab is on screen.
    public sealed partial class MainWindow
    {
        readonly ObservableCollection<ProcRow> procRows = new ObservableCollection<ProcRow>();
        Dictionary<uint, KeyValuePair<ulong, ulong>> procPrev = new Dictionary<uint, KeyValuePair<ulong, ulong>>();  // pid -> (cpu time, io bytes)
        Dictionary<uint, KeyValuePair<ulong, ulong>> procSpare = new Dictionary<uint, KeyValuePair<ulong, ulong>>(); // swapped with procPrev each second (no new dictionary every time)
        long procPrevTs;
        DispatcherTimer procTimer;
        int procPollMs = 1000;   // Processes tab update interval, set on Settings > Polling
        bool procBusy, procListBound;
        int procSort = 2;             // 0 name, 1 CPU, 2 memory, 3 disk (starts on memory, biggest first)
        bool procAsc = true;
        List<ProcGroup> procTop;      // top-level rows (apps and bundles)
        Dictionary<string, ProcGroup> procIndex = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> procExpanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string procSelKey;            // the row you selected (selection follows it when the order changes)
        bool procSettingSel, procDialogOpen;

        static readonly Brush[] heat = MakeHeat();

        static Brush[] MakeHeat()
        {
            // Like Task Manager: every cell has a navy tint, brighter blue for bigger values.
            Brush[] b = new Brush[8];
            for (int i = 0; i < 8; i++)
            {
                double f = i / 7.0;
                byte r = (byte)(22 + (18 - 22) * f), g = (byte)(38 + (92 - 38) * f), bl = (byte)(82 + (205 - 82) * f);
                b[i] = new SolidColorBrush(Windows.UI.Color.FromArgb(255, r, g, bl));
            }
            return b;
        }

        // Top stop = the colour of the last row's cell, bottom stop = the same colour fully see-through.
        static void FootFade(Microsoft.UI.Xaml.Media.GradientStop top, Microsoft.UI.Xaml.Media.GradientStop bottom, Brush b)
        {
            SolidColorBrush sb = b as SolidColorBrush;
            if (sb == null) return;
            Windows.UI.Color c = sb.Color;
            top.Color = c;
            bottom.Color = Windows.UI.Color.FromArgb(0, c.R, c.G, c.B);
        }

        static Brush Heat(double t)
        {
            if (t <= 0) return heat[0];
            int i = 1 + (int)(Math.Min(1.0, t) * 6.0);
            return heat[Math.Min(7, i)];
        }

        void SetProcessesActive(bool on)
        {
            if (on)
            {
                if (!procListBound)
                {
                    ProcList.ItemsSource = procRows; procListBound = true; UpdateProcSortMarks();
                    ProcList.LayoutUpdated += (a, b) => PlaceProcFade();
                }
                if (procTimer == null)
                {
                    procTimer = new DispatcherTimer();
                    procTimer.Interval = TimeSpan.FromMilliseconds(procPollMs);
                    procTimer.Tick += (a, b) => ProcTick();
                }
                procPrev.Clear();            // the first reading after opening the tab has no "before", so CPU starts at 0
                procPrevTs = 0;
                procTimer.Start();
                ProcTick();
            }
            else if (procTimer != null)
            {
                procTimer.Stop();
                // nothing is read or kept while the tab is hidden: rows, process lists and the native buffer are all released
                procRows.Clear();
                procTop = null;
                procIndex.Clear();
                procPrev.Clear();
                procSpare.Clear();
                ProcInfo.Release();
            }
        }

        // The fade under the list starts where the last row ends and reaches the bottom of the screen.
        // It is placed from the row itself, because the list can leave a gap before its footer.
        void PlaceProcFade()
        {
            if (procRows.Count == 0) return;
            FrameworkElement last = ProcList.ContainerFromIndex(procRows.Count - 1) as FrameworkElement;
            if (last == null || last.ActualHeight <= 0 || ProcFooter.ActualHeight <= 0) return;   // last row is far off screen

            double top = last.ActualHeight - ProcFooter.TransformToVisual(last).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            double height = Math.Max(ProcFooter.Height, ProcList.ActualHeight - procRows.Count * last.ActualHeight);

            if (Math.Abs(Canvas.GetTop(ProcFade) - top) > 0.5) Canvas.SetTop(ProcFade, top);
            if (Math.Abs(ProcFade.Height - height) > 0.5) ProcFade.Height = height;
        }

        async void ProcTick()
        {
            if (procBusy) return;
            procBusy = true;
            try
            {
                List<ProcInfo.Item> items = await System.Threading.Tasks.Task.Run(() => ProcInfo.Read());
                ApplyProcesses(items, Stopwatch.GetTimestamp());
            }
            catch { }
            finally { procBusy = false; }
        }

        // ---------------- Groups and bundles ----------------

        sealed class ProcGroup
        {
            public string Key = "";          // text shown (without the count)
            public string FullKey = "";      // unique id: "Bundle/Key" for rows inside a bundle
            public string Bundle = "";       // which bundle it belongs to ("" = a normal app)
            public string Path = "";
            public string Pkg = "";          // Microsoft Store package full name, if any
            public string IconKey = "";
            public int Count;
            public double Cpu, Disk, Mem;
            public List<ProcInfo.Item> Items = new List<ProcInfo.Item>();
            public List<ProcGroup> Children;  // rows shown when expanded: apps inside a bundle, or the single processes of an app
            public bool IsProc;          // a single process row (inside an expanded app): cannot be ended here
            public bool IsBundle;
            public bool Critical;        // Windows needs it: never ended or restarted here
            public bool Explorer;        // Windows Explorer: restart only
            public bool WebViewRuntime;  // only WebView2 runtime processes with no app owning them: not an app you can restart
            public bool Eco;             // at least one process of the app is in Efficiency mode
            public string RootPath = ""; // exe of the app's main process, used to start it again
            public bool PathFromMerged;  // the icon path came from a program you put inside this row (a program of the row itself replaces it)
            public bool Protected;       // Windows' own rules call it part of Windows: stays un-endable even if you move it to another group
        }

        const string BundleSystem = "System", BundleWin11 = "Windows 11", BundleServices = "Windows services", BundleSecurity = "Windows security",
                     BundleVendors = "Vendors and Drivers";

        static HashSet<string> Names(string list)
        {
            return new HashSet<string>(list.Split(','), StringComparer.OrdinalIgnoreCase);
        }

        // Core parts of Windows that must never be touched.
        static readonly HashSet<string> bundleSystemNames = Names(
            "system,registry,secure system,memory compression,smss,csrss,wininit,winlogon,services,lsass,lsm,fontdrvhost,dwm,sihost");
        // The Windows 11 shell: Start menu, search, taskbar helpers, input, settings host...
        static readonly HashSet<string> bundleWin11Names = Names(
            "startmenuexperiencehost,searchhost,searchapp,searchui,searchindexer,searchprotocolhost,searchfilterhost,shellexperiencehost," +
            "textinputhost,runtimebroker,shellhost,applicationframehost,widgets,widgetservice,lockapp,systemsettings,taskhostw,ctfmon," +
            "dllhost,backgroundtaskhost,useroobebroker,phoneexperiencehost,crossdeviceservice,crossdeviceresume,conhost,openconsole," +
            "aggregatorhost,tabtip");
        static readonly HashSet<string> bundleServicesNames = Names("svchost,spoolsv,wudfhost,audiodg,sppsvc,wmiprvse,dashost,unsecapp,compattelrunner," +
            "mousocoreworker,wudfcompanionhost,printfilterpipelinesvc");
        static readonly HashSet<string> bundleSecurityNames = Names("msmpeng,nissrv,securityhealthservice,securityhealthsystray,smartscreen,mpdefendercoreservice," +
            "ngciso,defenderaiplatformhost");
        // Vendor programs that live outside the Windows folders, matched by the name Windows shows for them.
        static readonly string[] vendorDisplayNames = {
            "NVIDIA Container", "Surface Experience Service", "Surface Service", "SurfaceApp", "HPPrintScanDoctor", "Memory Zone Drive Service" };
        // Windows parts that live outside the Windows folders, matched by the name Windows shows for them.
        static readonly string[] servicesDisplayNames = { "Microsoft Application Virtualization" };
        // Microsoft gaming and Office background parts that go under Windows 11 but can still be ended (matched on display name + exe name).
        static readonly string[] win11EndableNames = {
            "GameInputRawInputProxy", "GamingServices", "OfficeClickToRun", "Click-to-Run", "Office Push Notifications Utility", "OneDriveFile Co-Auth" };

        static readonly string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        static bool IsWebView(ProcInfo.Item it)
        {
            return string.Equals(it.Exe, "msedgewebview2.exe", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsChainProc(ProcInfo.Item it)
        {
            return IsWebView(it) || it.Exe.IndexOf("crashpad", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Walks up the parent chain of a WebView2 / crash-handler process to the app that started it (null if that app is gone).
        static ProcInfo.Item HostOf(ProcInfo.Item it, Dictionary<uint, ProcInfo.Item> byPid)
        {
            ProcInfo.Item cur = it;
            for (int i = 0; i < 16; i++)
            {
                ProcInfo.Item p;
                if (!byPid.TryGetValue(cur.Ppid, out p) || p.Pid == cur.Pid || p.Created > cur.Created) return null;
                if (!IsChainProc(p)) return p;
                cur = p;
            }
            return null;
        }

        static string CmdArg(string cmd, string name)
        {
            int i = cmd.IndexOf(name + "=", StringComparison.OrdinalIgnoreCase);
            if (i < 0) return "";
            i += name.Length + 1;
            int j = i;
            while (j < cmd.Length && cmd[j] != ' ' && cmd[j] != '"') j++;
            return cmd.Substring(i, j - i);
        }

        static string Pretty(string sub)
        {
            // "network.mojom.NetworkService" -> "Network Service"
            int dot = sub.LastIndexOf('.');
            if (dot >= 0) sub = sub.Substring(dot + 1);
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < sub.Length; i++)
            {
                if (i > 0 && char.IsUpper(sub[i]) && !char.IsUpper(sub[i - 1])) sb.Append(' ');
                sb.Append(sub[i]);
            }
            return sb.Length == 0 ? "Service" : sb.ToString();
        }

        // Name of a single process in an expanded app, like Task Manager: Browser, GPU Process, Utility: Network Service...
        static string ProcLabel(ProcInfo.Item it)
        {
            string exe = string.IsNullOrEmpty(it.Exe) ? "process" : it.Exe;
            string baseName = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe;
            string cmd = it.Cmd ?? "";
            bool web = IsWebView(it);
            bool edge = baseName.Equals("msedge", StringComparison.OrdinalIgnoreCase);
            string pre = web ? "WebView2 " : "";

            if (baseName.IndexOf("crashpad", StringComparison.OrdinalIgnoreCase) >= 0) return "Crashpad";
            string type = CmdArg(cmd, "--type");
            if (type.Length > 0)
            {
                if (type == "gpu-process") return pre + "GPU Process";
                if (type == "renderer")
                {
                    if (cmd.IndexOf("--extension-process", StringComparison.OrdinalIgnoreCase) >= 0) return pre + "Extension";
                    return web ? "WebView2 Page" : (edge ? "Tab" : "Renderer");
                }
                if (type == "utility")
                {
                    string sub = CmdArg(cmd, "--utility-sub-type");
                    return pre + "Utility: " + (sub.Length > 0 ? Pretty(sub) : "Service");
                }
                if (type == "crashpad-handler") return "Crashpad";
                return pre + type;
            }
            if (web) return "WebView2 Manager";
            if (edge) return "Browser";
            return baseName;
        }

        static bool Has(string text, params string[] words)
        {
            foreach (string w in words) if (text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        static bool IsWin11Endable(string exe, string app)
        {
            return Has(app + " " + exe, win11EndableNames);
        }

        // Only counts as a Windows part if the file really lives where Windows keeps it (so a look-alike exe in a user folder stays a normal app).
        // A built-in group you deleted in Settings is disbanded: its programs show as normal rows.
        static string BundleOf(string exe, string path, string app, string pkg)
        {
            string r = BundleOfRaw(exe, path, app, pkg);
            return (r.Length > 0 && GroupStore.IsDisbanded(r)) ? "" : r;
        }

        static string BundleOfRaw(string exe, string path, string app, string pkg)
        {
            string b = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe;

            // Terminal, Calculator, Notepad and Photos stay separate apps, outside every bundle.
            if (Has(pkg, "Microsoft.WindowsTerminal", "Microsoft.WindowsCalculator", "Microsoft.WindowsNotepad", "Microsoft.Windows.Photos")
                || Has(path, "\\Microsoft.WindowsTerminal", "\\Microsoft.WindowsCalculator", "\\Microsoft.WindowsNotepad", "\\Microsoft.Windows.Photos")
                || Has(b, "WindowsTerminal", "OpenConsole", "CalculatorApp", "PhotosApp")
                || string.Equals(b, "wt", StringComparison.OrdinalIgnoreCase)
                || string.Equals(b, "Notepad", StringComparison.OrdinalIgnoreCase)
                || string.Equals(b, "Calculator", StringComparison.OrdinalIgnoreCase))
                return "";

            // Vendor services by display name. This comes before the "is it really part of Windows" check, because they live in Program Files.
            if (app.Length > 0 && Has(app, vendorDisplayNames)) return BundleVendors;
            if (IsWin11Endable(exe, app)) return BundleWin11;
            if (app.Length > 0 && Has(app, servicesDisplayNames)) return BundleServices;
            // Widgets and Phone Link run from their own Microsoft Store packages (not the "Windows" ones), so the check below would skip them.
            if (bundleWin11Names.Contains(b) && (path.Length == 0 || Has(path, "\\WindowsApps\\Microsoft"))) return BundleWin11;

            bool inWin = path.StartsWith(winDir, StringComparison.OrdinalIgnoreCase);
            bool windowsApp = Has(path, "\\WindowsApps\\MicrosoftWindows.", "\\WindowsApps\\windows.", "\\WindowsApps\\Microsoft.Windows",
                                  "\\WindowsApps\\Microsoft.SecHealth", "\\SystemApps\\");
            // Store apps are also recognised by their package name, for when the file path can't be read.
            if (pkg.StartsWith("Microsoft.Windows", StringComparison.OrdinalIgnoreCase)
                || pkg.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase)
                || pkg.StartsWith("windows.", StringComparison.OrdinalIgnoreCase)) windowsApp = true;
            bool defender = Has(path, "\\Windows Defender\\", "\\Windows Security\\");
            bool inkShared = Has(path, "\\Common Files\\microsoft shared\\ink\\");   // the Touch Keyboard (TabTip) lives here, not in the Windows folder
            bool genuine = path.Length == 0 || inWin || windowsApp || defender || inkShared;
            if (!genuine) return "";
            if (path.Length > 0 && Has(path, "\\WindowsPowerShell\\")) return "";             // PowerShell stays a normal app
            if (path.Length > 0 && Has(path, "\\DriverStore\\")) return BundleVendors;        // hardware vendor services (Surface, Qualcomm, NVIDIA, Dolby...)

            string bundle = "";
            if (bundleSystemNames.Contains(b)) bundle = BundleSystem;
            else if (bundleWin11Names.Contains(b)) bundle = BundleWin11;
            else if (bundleServicesNames.Contains(b)) bundle = BundleServices;
            else if (bundleSecurityNames.Contains(b)) bundle = BundleSecurity;
            if (bundle.Length > 0) return bundle;
            if (path.Length == 0 && !windowsApp) return "";

            if (string.Equals(b, "explorer", StringComparison.OrdinalIgnoreCase)) return "";

            // not on the lists: go by the name Windows gives the file
            string n = app + " " + b;
            if (defender || Has(n, "Defender", "SmartScreen", "Windows Hello", "Biometric", "Credential Guard", "Security Health", "Windows Security", "VBS", "Sense"))
                return BundleSecurity;
            if (windowsApp || Has(n, "Settings", "Notification", "Widget", "Rundll32", "Aggregator", "GameInput", "Experience Host", "Shell", "COM Surrogate", "Touch Keyboard"))
                return BundleWin11;
            if (inWin && Has(path, "\\System32\\", "\\SysWOW64\\", "\\SystemApps\\", "\\ImmersiveControlPanel\\")
                && !Has(b, "cmd", "notepad", "taskmgr", "mmc", "regedit", "mspaint", "calc", "wt", "snippingtool", "msedge"))
                return BundleServices;   // other Windows host/service programs
            return "";
        }

        static string BundleGlyph(string bundle)
        {
            if (!GroupStore.IsBuiltIn(bundle)) return "\uE8B7";     // a group you made: folder icon
            if (bundle == BundleSystem) return "";
            if (bundle == BundleWin11) return "WIN";
            if (bundle == BundleVendors) return "";
            if (bundle == BundleServices) return "";
            if (bundle == BundleSecurity) return "";
            return "";
        }

        void ApplyProcesses(List<ProcInfo.Item> items, long ts)
        {
            double elapsed100ns = procPrevTs == 0 ? 0 : (ts - procPrevTs) * 1e7 / Stopwatch.Frequency;
            double elapsedSec = elapsed100ns / 1e7;
            int cores = Math.Max(1, Environment.ProcessorCount);

            Dictionary<uint, KeyValuePair<ulong, ulong>> now = procSpare;
            now.Clear();
            Dictionary<string, ProcGroup> leaves = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
            Dictionary<uint, ProcInfo.Item> byPid = new Dictionary<uint, ProcInfo.Item>(items.Count);
            foreach (ProcInfo.Item it in items) byPid[it.Pid] = it;

            // Programs you put inside another row (Settings > Grouping > Processes) follow that row's group.
            Dictionary<string, string> mergeBundle = null;
            if (GroupStore.HasMerges())
            {
                mergeBundle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (ProcInfo.Item it in items)
                {
                    ProcInfo.Item e0 = it;
                    if (IsChainProc(it)) { ProcInfo.Item h0 = HostOf(it, byPid); if (h0 != null) e0 = h0; }
                    if (GroupStore.MergeOf(e0.Exe) != null) continue;
                    string k0 = string.IsNullOrEmpty(e0.App) ? e0.Exe : e0.App;
                    if (mergeBundle.ContainsKey(k0)) continue;
                    string ch0 = GroupStore.OverrideOf(e0.Exe);
                    mergeBundle[k0] = ch0 != null ? ch0 : BundleOf(e0.Exe, e0.Path ?? "", e0.App ?? "", e0.Pkg ?? "");
                }
            }

            foreach (ProcInfo.Item it in items)
            {
                now[it.Pid] = new KeyValuePair<ulong, ulong>(it.CpuTime100ns, it.IoBytes);

                // WebView2 (and its crash handler) processes belong to the app that started them, like Task Manager shows it.
                // Only runtime processes whose app is gone stay together in the "Microsoft Edge WebView2" row.
                ProcInfo.Item eff = it;
                if (IsChainProc(it)) { ProcInfo.Item host = HostOf(it, byPid); if (host != null) eff = host; }

                string key = string.IsNullOrEmpty(eff.App) ? eff.Exe : eff.App;   // every process of an app (tabs, GPU, helpers...) lands in one row
                if (key.Length == 0) key = "(unknown)";
                string rule = BundleOf(eff.Exe, eff.Path ?? "", eff.App ?? "", eff.Pkg ?? "");
                string bundle = rule;
                string chosen = GroupStore.OverrideOf(eff.Exe);       // a group you picked in Settings > Grouping beats Windows' own rules
                if (chosen != null) bundle = chosen;
                string mk = GroupStore.MergeOf(eff.Exe);      // a row you put this program inside beats everything above
                if (mk != null)
                {
                    key = mk;
                    string pb;
                    bundle = (mergeBundle != null && mergeBundle.TryGetValue(mk, out pb)) ? pb : "";
                }
                string full = (bundle.Length > 0 ? bundle + "/" : "") + key;

                ProcGroup g;
                if (!leaves.TryGetValue(full, out g))
                {
                    g = new ProcGroup();
                    g.Key = key; g.FullKey = full; g.Bundle = bundle;
                    leaves[full] = g;
                }

                // Windows parts stay protected even when their group is disbanded
                if (BundleOfRaw(eff.Exe, eff.Path ?? "", eff.App ?? "", eff.Pkg ?? "").Length > 0 && !IsWin11Endable(eff.Exe, eff.App ?? "")) g.Protected = true;

                double c = 0, d = 0;
                KeyValuePair<ulong, ulong> prev;
                if (elapsed100ns > 0 && procPrev.TryGetValue(it.Pid, out prev))
                {
                    if (it.CpuTime100ns >= prev.Key) c = (it.CpuTime100ns - prev.Key) / (elapsed100ns * cores) * 100.0;
                    if (it.IoBytes >= prev.Value && elapsedSec > 0) d = (it.IoBytes - prev.Value) / elapsedSec;
                }

                it.CpuPct = c; it.DiskBps = d;
                g.Count++;
                g.Items.Add(it);
                g.Mem += it.MemBytes; g.Cpu += c; g.Disk += d;
                if ((g.Path.Length == 0 || (g.PathFromMerged && mk == null)) && !string.IsNullOrEmpty(eff.Path)) { g.Path = eff.Path; g.Pkg = eff.Pkg ?? ""; g.PathFromMerged = mk != null; }
            }
            procSpare = procPrev;
            procPrev = now;
            procPrevTs = ts;

            MergeHelpers(leaves);

            List<ProcGroup> top = new List<ProcGroup>();
            Dictionary<string, ProcGroup> bundles = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ProcGroup> index = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);

            foreach (ProcGroup leaf in leaves.Values)
            {
                Classify(leaf);
                if (leaf.Protected) leaf.Critical = true;     // a Windows part can't be ended from here, wherever you put it
                index[leaf.FullKey] = leaf;
                if (leaf.Bundle.Length == 0) { top.Add(leaf); continue; }
                ProcGroup b;
                if (!bundles.TryGetValue(leaf.Bundle, out b))
                {
                    b = new ProcGroup();
                    b.Key = leaf.Bundle; b.FullKey = leaf.Bundle; b.Bundle = leaf.Bundle;
                    b.IsBundle = true; b.Critical = true;
                    b.Children = new List<ProcGroup>();
                    bundles[leaf.Bundle] = b;
                }
                b.Children.Add(leaf);
                b.Count += leaf.Count;
                b.Cpu += leaf.Cpu; b.Mem += leaf.Mem; b.Disk += leaf.Disk;
            }
            foreach (ProcGroup b in bundles.Values) { top.Add(b); index[b.FullKey] = b; }

            procTop = top;
            procIndex = index;
            RenderProcesses();

            ProcCpuTotal.Text = cpuNow.ToString("0") + "%";
            ProcMemTotal.Text = memNow.ToString("0") + "%";
            ProcDiskTotal.Text = diskPct.ToString("0") + "%";
        }

        // Names that mean "background helper of some other app" (updaters, crash reporters, helper services...).
        static bool IsHelperExe(string exe)
        {
            return Has(exe, "update", "crash", "report", "helper", "service", "daemon", "agent", "notif", "vbcscompiler", "msbuild");
        }

        static bool IsHelperGroup(ProcGroup g)
        {
            foreach (ProcInfo.Item it in g.Items) if (!IsHelperExe(it.Exe)) return false;
            return true;
        }

        // The folder an app is installed in (first folder inside AppData\Local, Program Files...). "" when it is not a plain install folder.
        static string InstallRoot(string path)
        {
            string[] bases = new string[]
            {
                System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };
            foreach (string b in bases)
            {
                if (b.Length == 0 || !path.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                string rest = path.Substring(b.Length + 1);
                int i = rest.IndexOf('\\');
                if (i <= 0) return "";
                string first = rest.Substring(0, i);
                if (first.Equals("Microsoft", StringComparison.OrdinalIgnoreCase) || first.Equals("Programs", StringComparison.OrdinalIgnoreCase)
                    || first.Equals("Packages", StringComparison.OrdinalIgnoreCase) || first.Equals("Temp", StringComparison.OrdinalIgnoreCase)
                    || first.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase) || first.Equals("Common Files", StringComparison.OrdinalIgnoreCase)
                    || first.StartsWith("Windows", StringComparison.OrdinalIgnoreCase))
                    return "";
                return b + "\\" + first;
            }
            return "";
        }

        // Background helpers (e.g. Discord's updater) go underneath the main app that lives in the same install folder.
        static void MergeHelpers(Dictionary<string, ProcGroup> leaves)
        {
            Dictionary<string, List<ProcGroup>> byRoot = new Dictionary<string, List<ProcGroup>>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcGroup g in leaves.Values)
            {
                if (g.Bundle.Length > 0 || g.Path.Length == 0) continue;
                string root = InstallRoot(g.Path);
                if (root.Length == 0) continue;
                List<ProcGroup> l;
                if (!byRoot.TryGetValue(root, out l)) { l = new List<ProcGroup>(); byRoot[root] = l; }
                l.Add(g);
            }
            foreach (List<ProcGroup> l in byRoot.Values)
            {
                if (l.Count < 2) continue;
                ProcGroup target = null;
                foreach (ProcGroup g in l)
                {
                    bool web = true;
                    foreach (ProcInfo.Item it in g.Items) if (!IsWebView(it)) web = false;
                    if (web) { target = null; break; }
                    if (!IsHelperGroup(g) && (target == null || g.Mem > target.Mem)) target = g;
                }
                if (target == null) continue;
                foreach (ProcGroup g in l)
                {
                    if (g == target || !IsHelperGroup(g)) continue;
                    target.Count += g.Count;
                    target.Items.AddRange(g.Items);
                    target.Mem += g.Mem; target.Cpu += g.Cpu; target.Disk += g.Disk;
                    leaves.Remove(g.FullKey);
                }
            }
        }

        static bool Expandable(ProcGroup g)
        {
            return g.IsBundle ? (g.Children != null && g.Children.Count > 0) : (!g.IsProc && g.Count > 1);
        }

        // The single-process rows of an expanded app are only made when you actually open it (names, labels and all).
        List<ProcGroup> BuildProcs(ProcGroup leaf)
        {
            List<ProcGroup> procs = new List<ProcGroup>(leaf.Items.Count);
            Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcInfo.Item it in leaf.Items)
            {
                ProcGroup pr = new ProcGroup();
                pr.IsProc = true; pr.Critical = true; pr.Bundle = leaf.Bundle;
                pr.Key = ProcLabel(it);
                pr.FullKey = leaf.FullKey + "#" + it.Pid;
                pr.Count = 1; pr.Items.Add(it);
                pr.Cpu = it.CpuPct; pr.Disk = it.DiskBps; pr.Mem = it.MemBytes; pr.Eco = it.Eco;
                pr.IconKey = leaf.IconKey; pr.Path = leaf.Path; pr.Pkg = leaf.Pkg;
                int n; seen.TryGetValue(pr.Key, out n); seen[pr.Key] = n + 1;
                procs.Add(pr);
            }
            // same label twice (several tabs...): tell them apart by process id
            foreach (ProcGroup pr in procs)
            {
                if (seen[pr.Key] > 1) pr.Key += " (PID " + pr.Items[0].Pid + ")";
                procIndex[pr.FullKey] = pr;
            }
            return procs;
        }

        void EmitRow(ProcGroup g, int level, List<ProcGroup> order, List<int> levels)
        {
            order.Add(g); levels.Add(level);
            if (Expandable(g) && procExpanded.Contains(g.FullKey))
            {
                List<ProcGroup> kids = g.IsBundle ? new List<ProcGroup>(g.Children) : BuildProcs(g);
                SortGroups(kids);
                foreach (ProcGroup k in kids) EmitRow(k, level + 1, order, levels);
            }
        }

        void SortGroups(List<ProcGroup> list)
        {
            Comparison<ProcGroup> cmp;
            if (procSort == 1) cmp = (x, y) => y.Cpu.CompareTo(x.Cpu);
            else if (procSort == 2) cmp = (x, y) => y.Mem.CompareTo(x.Mem);
            else if (procSort == 3) cmp = (x, y) => y.Disk.CompareTo(x.Disk);
            else cmp = (x, y) => string.Compare(x.Key, y.Key, StringComparison.OrdinalIgnoreCase);
            list.Sort((x, y) =>
            {
                int c = cmp(x, y);
                if (!procAsc) c = -c;          // numeric columns start high-to-low, Name starts A-Z
                if (c != 0) return c;
                return string.Compare(x.Key, y.Key, StringComparison.OrdinalIgnoreCase);
            });
        }

        // Sorts the data and hands it to the rows. The rows themselves are never moved, added or removed
        // (except at the very end when the number of rows changes), so nothing is redrawn - only changed numbers update.
        void RenderProcesses()
        {
            if (procTop == null) return;

            List<ProcGroup> top = new List<ProcGroup>(procTop);
            SortGroups(top);

            List<ProcGroup> order = new List<ProcGroup>();
            List<int> levels = new List<int>();
            procForced.Clear();
            if (procQuery.Length == 0) foreach (ProcGroup t in top) EmitRow(t, 0, order, levels);
            else foreach (ProcGroup t in top) EmitFiltered(t, 0, order, levels, procQuery);   // the search box

            while (procRows.Count < order.Count) procRows.Add(new ProcRow());
            while (procRows.Count > order.Count) procRows.RemoveAt(procRows.Count - 1);

            for (int i = 0; i < order.Count; i++)
            {
                ProcGroup g = order[i];
                double cpu = Math.Min(100.0, g.Cpu);

                Microsoft.UI.Xaml.Media.ImageSource ic = null;
                if (g.IsBundle && g.Key == BundleWin11) ic = Win11Icon();
                else if (!g.IsBundle && g.IconKey.Length > 0)
                {
                    if (!iconCache.TryGetValue(g.IconKey, out ic) && !iconAsked.Contains(g.IconKey)) LoadIcon(g.IconKey, g.Path, g.Pkg);
                }

                procRows[i].Assign(
                    g.FullKey,
                    g.Count > 1 ? g.Key + " (" + g.Count + ")" : g.Key,
                    cpu < 0.05 ? "0%" : cpu.ToString("0.0") + "%",
                    ProcMem(g.Mem),
                    g.Disk / 1048576.0 < 0.05 ? "0 MB/s" : (g.Disk / 1048576.0).ToString("0.0") + " MB/s",
                    Heat(cpu / 40.0),
                    Heat(g.Mem / (1.5 * 1073741824.0)),
                    Heat(g.Disk / (20.0 * 1048576.0)),
                    ic,
                    levels[i],
                    Expandable(g),
                    Expandable(g) && (procExpanded.Contains(g.FullKey) || procForced.Contains(g.FullKey)),
                    g.IsBundle ? BundleGlyph(g.Key) : "",
                    !g.IsBundle && g.Eco);
            }

            // the stat columns fade out under the last row, starting from that row's own colours
            if (order.Count > 0)
            {
                ProcGroup lastG = order[order.Count - 1];
                double lastCpu = Math.Min(100.0, lastG.Cpu);
                FootFade(FootCpuTop, FootCpuBot, Heat(lastCpu / 40.0));
                FootFade(FootMemTop, FootMemBot, Heat(lastG.Mem / (1.5 * 1073741824.0)));
                FootFade(FootDiskTop, FootDiskBot, Heat(lastG.Disk / (20.0 * 1048576.0)));
            }

            UpdateProcButtons();

            // keep the selection on the same row even though its position changed
            if (procSelKey != null)
            {
                for (int i = 0; i < procRows.Count; i++)
                {
                    if (procRows[i].Key == procSelKey)
                    {
                        if (ProcList.SelectedIndex != i)
                        {
                            procSettingSel = true;
                            ProcList.SelectedIndex = i;
                            procSettingSel = false;
                        }
                        break;
                    }
                }
            }
        }

        void ProcChevron_Tapped(object sender, TappedRoutedEventArgs e)
        {
            string k = ((FrameworkElement)sender).Tag as string;
            e.Handled = true;
            if (string.IsNullOrEmpty(k)) return;
            if (!procExpanded.Add(k)) procExpanded.Remove(k);
            RenderProcesses();
        }

        void ProcList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (procSettingSel) return;
            ProcRow r = ProcList.SelectedItem as ProcRow;
            procSelKey = r == null ? null : r.Key;
            UpdateProcButtons();
        }

        static string ProcMem(double bytes)
        {
            return (bytes / 1048576.0).ToString("N1", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }

        void ProcHeader_Tapped(object sender, TappedRoutedEventArgs e)
        {
            int col = int.Parse((string)((FrameworkElement)sender).Tag);
            if (col == procSort) procAsc = !procAsc;
            else { procSort = col; procAsc = true; }
            UpdateProcSortMarks();
            RenderProcesses();
        }

        void UpdateProcSortMarks()
        {
            // small chevron above the sorted column: down = biggest first / Z-A, up = smallest first / A-Z
            string glyph = procSort == 0 ? (procAsc ? "" : "") : (procAsc ? "" : "");
            FontIcon[] icons = new FontIcon[] { ProcSortName, ProcSortCpu, ProcSortMem, ProcSortDisk };
            for (int i = 0; i < icons.Length; i++)
            {
                icons[i].Visibility = i == procSort ? Visibility.Visible : Visibility.Collapsed;
                icons[i].Glyph = glyph;
            }
        }

        // ---------------- End task / Restart ----------------

        void Classify(ProcGroup g)
        {
            HashSet<uint> pids = new HashSet<uint>();
            foreach (ProcInfo.Item it in g.Items) pids.Add(it.Pid);

            ProcInfo.Item root = g.Items[0];
            bool haveRoot = false, allWeb = true, anyEco = false, hasUser = false;
            bool hasMain = false;
            foreach (ProcInfo.Item it in g.Items) { if (it.Session != 0) hasUser = true; if (!IsHelperExe(it.Exe)) hasMain = true; }
            if (!hasUser) g.Critical = true;     // only background Windows-session processes: leave alone (an app with a window plus a helper service is fine)
            foreach (ProcInfo.Item it in g.Items)
            {
                if (string.Equals(it.Exe, "explorer.exe", StringComparison.OrdinalIgnoreCase)) g.Explorer = true;
                if (!IsWebView(it)) allWeb = false;
                if (it.Eco) anyEco = true;
                // the main process = one whose parent is not part of the same app (oldest one if several)
                if (!pids.Contains(it.Ppid) && !string.IsNullOrEmpty(it.Path) && (it.Session != 0 || !hasUser) && (!hasMain || !IsHelperExe(it.Exe)) && (!haveRoot || it.Created < root.Created))
                {
                    root = it;
                    haveRoot = true;
                }
            }
            g.WebViewRuntime = allWeb;
            g.Eco = anyEco;      // one process in Efficiency mode is enough to show the leaf on the app row
            g.RootPath = haveRoot ? root.Path : "";
            if (g.RootPath.Length == 0)
                foreach (ProcInfo.Item it in g.Items) if (!string.IsNullOrEmpty(it.Path)) { g.RootPath = it.Path; break; }
            if (g.RootPath.Length == 0) g.Critical = true;   // could not even look at it: leave it alone

            // icon: Store apps use their package logo, everything else the exe's own icon
            string pkg = "";
            if (!allWeb) foreach (ProcInfo.Item it in g.Items) if (!string.IsNullOrEmpty(it.Pkg)) { pkg = it.Pkg; break; }   // the bare WebView2 runtime keeps its own icon
            g.Pkg = pkg;
            g.IconKey = pkg.Length > 0 ? "pkg:" + pkg : g.Path;
        }

        ProcGroup SelectedGroup()
        {
            ProcGroup g;
            if (procSelKey != null && procIndex.TryGetValue(procSelKey, out g)) return g;
            return null;
        }

        // The one rule for what may be ended. The End task button, its click and the Delete key all use it.
        static bool CanEnd(ProcGroup g)
        {
            return g != null && !g.IsBundle && !g.IsProc && !g.Critical && !g.WebViewRuntime && !g.Explorer;
        }

        // Delete = End task, for the row that is highlighted right now.
        void ProcView_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key != Windows.System.VirtualKey.Delete || e.KeyStatus.WasKeyDown) return;   // holding the key counts once
            ProcRow r = ProcList.SelectedItem as ProcRow;
            if (r == null || r.Key != procSelKey || !CanEnd(SelectedGroup())) return;
            e.Handled = true;
            ProcEnd_Click(ProcEndBtn, null);
        }

        void UpdateProcButtons()
        {
            ProcGroup g = SelectedGroup();
            bool ok = g != null && !g.IsBundle && !g.IsProc && !g.Critical && !g.WebViewRuntime;
            ProcEndBtn.IsEnabled = CanEnd(g);              // Explorer can only be restarted
            ProcRestartBtn.IsEnabled = ok;
        }

        // Ends every process of the group. Returns true if they are all gone.
        static bool KillAllAndWait(ProcGroup g, int waitMs)
        {
            List<Process> ps = new List<Process>();
            List<Process> all = new List<Process>();
            foreach (ProcInfo.Item it in g.Items)
            {
                Process p;
                try { p = Process.GetProcessById((int)it.Pid); } catch { continue; }
                all.Add(p);
                if (it.Session != 0) ps.Add(p);      // only the app's own (user session) processes must be gone
                try { p.Kill(); } catch { }
            }
            if (ps.Count == 0) ps = all;

            DateTime end = DateTime.UtcNow.AddMilliseconds(waitMs);
            foreach (Process p in ps)
            {
                try
                {
                    int left = (int)(end - DateTime.UtcNow).TotalMilliseconds;
                    if (!p.HasExited && !p.WaitForExit(Math.Max(1, left))) return false;
                }
                catch { return false; }
            }
            return true;
        }

        // WinUI 3 message box in the middle of the window.
        async void ShowProcMessage(string title, string text)
        {
            if (procDialogOpen) return;
            procDialogOpen = true;
            try
            {
                ContentDialog d = new ContentDialog();
                d.XamlRoot = Nav.XamlRoot;
                d.Title = title;
                d.Content = text;
                d.CloseButtonText = "OK";
                d.DefaultButton = ContentDialogButton.Close;
                await d.ShowAsync();
            }
            catch { }
            finally { procDialogOpen = false; }
        }

        async void ProcEnd_Click(object sender, RoutedEventArgs e)
        {
            ProcGroup g = SelectedGroup();
            if (!CanEnd(g)) return;

            ProcEndBtn.IsEnabled = false;
            ProcRestartBtn.IsEnabled = false;
            bool gone = await System.Threading.Tasks.Task.Run(() => KillAllAndWait(g, 3000));
            UpdateProcButtons();
            if (!gone) ShowProcMessage("Could not end this", g.Key + " could not be ended. Windows may be protecting it, or it needs higher permissions.");
        }

        static void RestartLog(string m)
        {
            try
            {
                string d = System.IO.Path.GetDirectoryName(iconDir);
                Directory.CreateDirectory(d);
                File.AppendAllText(System.IO.Path.Combine(d, "restart.log"), DateTime.Now.ToString("HH:mm:ss.fff ") + m + "\r\n");
            }
            catch { }
        }

        // Starts a program as the normal desktop user (not administrator) by borrowing Explorer's identity. Instant, no shell involved.
        static class UserLaunch
        {
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            struct STARTUPINFO
            {
                public int cb; public string lpReserved, lpDesktop, lpTitle;
                public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
                public short wShowWindow, cbReserved2;
                public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
            }
            [StructLayout(LayoutKind.Sequential)]
            struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

            [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
            [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
            [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr token);
            [DllImport("advapi32.dll", SetLastError = true)]
            static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int impersonationLevel, int tokenType, out IntPtr newToken);
            [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            static extern bool CreateProcessWithTokenW(IntPtr token, uint logonFlags, string app, StringBuilder cmd, uint flags,
                                                       IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

            public static bool Start(string commandLine, string workDir)
            {
                IntPtr hp = IntPtr.Zero, tok = IntPtr.Zero, dup = IntPtr.Zero;
                try
                {
                    Process[] ex = Process.GetProcessesByName("explorer");
                    if (ex.Length == 0) return false;
                    hp = OpenProcess(0x1000 | 0x0400, false, (uint)ex[0].Id);
                    if (hp == IntPtr.Zero) return false;
                    if (!OpenProcessToken(hp, 0x0001 | 0x0002 | 0x0008, out tok)) return false;
                    if (!DuplicateTokenEx(tok, 0x02000000, IntPtr.Zero, 2, 1, out dup)) return false;

                    STARTUPINFO si = new STARTUPINFO();
                    si.cb = Marshal.SizeOf<STARTUPINFO>();
                    si.lpDesktop = "winsta0\\default";
                    PROCESS_INFORMATION pi;
                    bool ok = CreateProcessWithTokenW(dup, 0, null, new StringBuilder(commandLine), 0, IntPtr.Zero, workDir, ref si, out pi);
                    if (ok) { CloseHandle(pi.hProcess); CloseHandle(pi.hThread); }
                    else RestartLog("CreateProcessWithTokenW error " + Marshal.GetLastWin32Error());
                    return ok;
                }
                catch (Exception e) { RestartLog("UserLaunch: " + e.Message); return false; }
                finally
                {
                    if (dup != IntPtr.Zero) CloseHandle(dup);
                    if (tok != IntPtr.Zero) CloseHandle(tok);
                    if (hp != IntPtr.Zero) CloseHandle(hp);
                }
            }
        }

        // ---- Spotify (store, normal exe, Spicetify...: all run as Spotify.exe): keep the music going across a restart ----
        static bool IsSpotify(ProcGroup g)
        {
            foreach (ProcInfo.Item it in g.Items)
                if (string.Equals(it.Exe, "Spotify.exe", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static Windows.Media.Control.GlobalSystemMediaTransportControlsSession FindSpotifySession()
        {
            try
            {
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager mgr =
                    Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().GetAwaiter().GetResult();
                foreach (Windows.Media.Control.GlobalSystemMediaTransportControlsSession s in mgr.GetSessions())
                    if (s.SourceAppUserModelId.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0) return s;
            }
            catch { }
            return null;
        }

        sealed class SpotifyState { public string Title = ""; public TimeSpan Pos; }

        // What Spotify is playing right now and how far into the song it is (null if nothing is playing).
        static SpotifyState SpotifyNow()
        {
            Windows.Media.Control.GlobalSystemMediaTransportControlsSession s = FindSpotifySession();
            if (s == null) return null;
            try
            {
                if (s.GetPlaybackInfo().PlaybackStatus != Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) return null;
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionTimelineProperties tl = s.GetTimelineProperties();
                TimeSpan pos = tl.Position;
                TimeSpan since = DateTimeOffset.Now - tl.LastUpdatedTime;     // Windows only refreshes the position now and then
                if (since > TimeSpan.Zero && since < TimeSpan.FromMinutes(10)) pos += since;
                Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties mp =
                    s.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
                SpotifyState st = new SpotifyState();
                st.Title = mp.Title ?? "";
                st.Pos = pos;
                RestartLog("spotify now: \"" + st.Title + "\" at " + (int)pos.TotalSeconds + " s");
                return st;
            }
            catch { return null; }
        }

        // Waits for the new Spotify to show up in Windows' media controls, goes back to the same spot in the same song and presses Play
        // (on Spotify only, never another app).
        static void ResumeSpotify(SpotifyState st)
        {
            Stopwatch sw = Stopwatch.StartNew();
            TimeSpan slack = TimeSpan.FromSeconds(3);
            bool wantSeek = st.Title.Length > 0 && st.Pos > slack;
            int seeks = 0;
            while (sw.ElapsedMilliseconds < 10000)
            {
                Windows.Media.Control.GlobalSystemMediaTransportControlsSession s = FindSpotifySession();
                if (s != null)
                {
                    try
                    {
                        Windows.Media.Control.GlobalSystemMediaTransportControlsSessionMediaProperties mp =
                            s.TryGetMediaPropertiesAsync().AsTask().GetAwaiter().GetResult();
                        bool sameSong = string.Equals(mp.Title ?? "", st.Title, StringComparison.OrdinalIgnoreCase);
                        bool atSpot = !wantSeek || !sameSong || s.GetTimelineProperties().Position >= st.Pos - slack;

                        if (!atSpot && seeks < 5)
                        {
                            seeks++;
                            bool ok = s.TryChangePlaybackPositionAsync(st.Pos.Ticks).AsTask().GetAwaiter().GetResult();
                            RestartLog("spotify seek to " + (int)st.Pos.TotalSeconds + " s (" + ok + ") at " + sw.ElapsedMilliseconds + " ms");
                            System.Threading.Thread.Sleep(300);
                            continue;
                        }

                        if (s.GetPlaybackInfo().PlaybackStatus == Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                        { RestartLog("spotify playing again at " + sw.ElapsedMilliseconds + " ms"); return; }

                        bool played = s.TryPlayAsync().AsTask().GetAwaiter().GetResult();
                        RestartLog("spotify play pressed (" + played + ") at " + sw.ElapsedMilliseconds + " ms");
                        System.Threading.Thread.Sleep(500);
                        continue;
                    }
                    catch { }
                }
                System.Threading.Thread.Sleep(300);
            }
            RestartLog("spotify: could not resume within 10 s");
        }

        static bool WaitForApp(string name, int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (true)
            {
                if (Process.GetProcessesByName(name).Length > 0) return true;
                if (DateTime.UtcNow >= end) return false;
                System.Threading.Thread.Sleep(50);
            }
        }

        // Everything needed to start the app again, worked out BEFORE it is ended so nothing is looked up while it is down.
        sealed class RelaunchPlan
        {
            public string Path = "", Dir = "", Name = "", Exe = "";
            public string Updater = "";   // Squirrel apps (Discord, Slack...): Update.exe --processStart
            public string Aumid = "";     // Microsoft Store apps
        }

        static RelaunchPlan PlanRelaunch(string path, string pkg)
        {
            RelaunchPlan p = new RelaunchPlan();
            string dir = System.IO.Path.GetDirectoryName(path) ?? "";
            p.Exe = System.IO.Path.GetFileName(path);

            // Auto-updating apps keep every version in app-x.y.z: if the old folder is gone, use the newest
            if (pkg.Length == 0 && !File.Exists(path))
            {
                try
                {
                    string parent = System.IO.Path.GetDirectoryName(dir);
                    if (parent != null && System.IO.Path.GetFileName(dir).StartsWith("app-", StringComparison.OrdinalIgnoreCase))
                    {
                        string best = null;
                        Version bestV = null;
                        foreach (string d in Directory.GetDirectories(parent, "app-*"))
                        {
                            Version v;
                            if (!File.Exists(System.IO.Path.Combine(d, p.Exe))) continue;
                            if (Version.TryParse(System.IO.Path.GetFileName(d).Substring(4), out v) && (bestV == null || v > bestV)) { bestV = v; best = d; }
                        }
                        if (best != null) { path = System.IO.Path.Combine(best, p.Exe); dir = best; }
                    }
                }
                catch { }
            }
            p.Path = path; p.Dir = dir;
            p.Name = System.IO.Path.GetFileNameWithoutExtension(path);

            string upd = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(dir) ?? "", "Update.exe");
            if (System.IO.Path.GetFileName(dir).StartsWith("app-", StringComparison.OrdinalIgnoreCase) && File.Exists(upd)) p.Updater = upd;

            if (pkg.Length > 0)
            {
                try
                {
                    Windows.Management.Deployment.PackageManager pm = new Windows.Management.Deployment.PackageManager();
                    Windows.ApplicationModel.Package pk = pm.FindPackageForUser("", pkg);
                    if (pk != null)
                    {
                        IReadOnlyList<Windows.ApplicationModel.Core.AppListEntry> es = pk.GetAppListEntriesAsync().AsTask().GetAwaiter().GetResult();
                        if (es.Count > 0) p.Aumid = es[0].AppUserModelId;
                    }
                }
                catch { }
            }
            RestartLog("plan: " + path + "  updater=" + p.Updater + "  store=" + p.Aumid);
            return p;
        }

        // Starts the app again right away and confirms it is running. Several ways, fastest first; each gets a short window.
        static bool Relaunch(RelaunchPlan p)
        {
            Stopwatch sw = Stopwatch.StartNew();
            List<KeyValuePair<string, Func<bool>>> ways = new List<KeyValuePair<string, Func<bool>>>();

            if (p.Aumid.Length > 0)
                ways.Add(new KeyValuePair<string, Func<bool>>("store app", () => { Process.Start("explorer.exe", "shell:appsFolder\\" + p.Aumid); return true; }));
            if (p.Updater.Length > 0)
                ways.Add(new KeyValuePair<string, Func<bool>>("updater (user)", () => UserLaunch.Start("\"" + p.Updater + "\" --processStart \"" + p.Exe + "\"", System.IO.Path.GetDirectoryName(p.Updater))));
            ways.Add(new KeyValuePair<string, Func<bool>>("exe (user)", () => UserLaunch.Start("\"" + p.Path + "\"", p.Dir)));
            ways.Add(new KeyValuePair<string, Func<bool>>("explorer", () => { Process.Start("explorer.exe", "\"" + p.Path + "\""); return true; }));
            ways.Add(new KeyValuePair<string, Func<bool>>("direct", () =>
            {
                ProcessStartInfo si = new ProcessStartInfo(p.Path);
                si.UseShellExecute = true;
                si.WorkingDirectory = p.Dir;
                Process.Start(si);
                return true;
            }));

            foreach (KeyValuePair<string, Func<bool>> w in ways)
            {
                bool launched = false;
                try { launched = w.Value(); } catch (Exception ex) { RestartLog(w.Key + " failed: " + ex.Message); }
                RestartLog(w.Key + (launched ? " started" : " not started") + " at " + sw.ElapsedMilliseconds + " ms");
                if (!launched) continue;
                if (WaitForApp(p.Name, 4000)) { RestartLog("running after " + w.Key + " at " + sw.ElapsedMilliseconds + " ms"); return true; }
            }
            RestartLog("gave up after " + sw.ElapsedMilliseconds + " ms");
            return false;
        }

        async void ProcRestart_Click(object sender, RoutedEventArgs e)
        {
            ProcGroup g = SelectedGroup();
            if (g == null || g.IsBundle || g.Critical || g.WebViewRuntime) return;

            string path = g.RootPath;
            bool explorer = g.Explorer;
            bool self = false;
            foreach (ProcInfo.Item it in g.Items) if (it.Pid == (uint)Environment.ProcessId) self = true;

            ProcRestartBtn.IsEnabled = false;
            ProcEndBtn.IsEnabled = false;
            try
            {
                if (self)
                {
                    // start the new copy first, then close this one
                    ProcessStartInfo si = new ProcessStartInfo(path);
                    si.UseShellExecute = true;
                    si.WorkingDirectory = System.IO.Path.GetDirectoryName(path);
                    Process.Start(si);
                    Environment.Exit(0);
                    return;
                }

                bool started = true;
                bool ok = await System.Threading.Tasks.Task.Run(() =>
                {
                    RelaunchPlan plan = explorer ? null : PlanRelaunch(path, g.Pkg ?? "");   // everything is looked up before the app is ended
                    SpotifyState spot = (!explorer && IsSpotify(g)) ? SpotifyNow() : null;     // music playing now? then it should carry on afterwards
                    Stopwatch kw = Stopwatch.StartNew();
                    if (!KillAllAndWait(g, 3000)) return false;
                    RestartLog("ended in " + kw.ElapsedMilliseconds + " ms");

                    if (explorer)
                    {
                        // Windows starts the desktop again by itself; only start it if that did not happen
                        System.Threading.Thread.Sleep(4000);
                        if (Process.GetProcessesByName("explorer").Length == 0) Process.Start("explorer.exe");
                    }
                    else
                    {
                        started = Relaunch(plan);
                        if (started && spot != null) System.Threading.Tasks.Task.Run(() => ResumeSpotify(spot));
                    }
                    return true;
                });
                if (ok && !started) ShowProcMessage("Could not restart this", g.Key + " was ended, but it did not start again. You can open it yourself from the Start menu.");
                if (!ok) ShowProcMessage("Could not end this", g.Key + " could not be ended, so it was not restarted. Windows may be protecting it, or it needs higher permissions.");
            }
            catch { ShowProcMessage("Could not end this", g.Key + " could not be restarted."); }
            UpdateProcButtons();
        }

        // ---------------- App icons: cached in memory and on disk, Store apps use their package logo ----------------

        static readonly Dictionary<string, Microsoft.UI.Xaml.Media.ImageSource> iconCache =
            new Dictionary<string, Microsoft.UI.Xaml.Media.ImageSource>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> iconAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly System.Threading.SemaphoreSlim iconGate = new System.Threading.SemaphoreSlim(3);
        static readonly string iconDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky", "icons");

        // Raised (on the UI thread) whenever an icon has finished loading, so other tabs can pick it up.
        static event Action<string> IconReady;

        static readonly Dictionary<string, int> iconFails = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // A failed icon is tried again a few seconds later (up to 4 times) instead of being given up on for good.
        static void IconFailed(string key)
        {
            int n;
            iconFails.TryGetValue(key, out n);
            iconFails[key] = ++n;
            if (n >= 4) { iconCache[key] = null; return; }
            System.Threading.Tasks.Task.Delay(4000).ContinueWith(t => iconAsked.Remove(key),
                System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
        }

        // The Windows 11 logo for the "Windows 11" bundle, saved next to the other cached icons.
        const string Win11Png = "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";
        static Microsoft.UI.Xaml.Media.ImageSource win11Icon;

        static Microsoft.UI.Xaml.Media.ImageSource Win11Icon()
        {
            if (win11Icon != null) return win11Icon;
            try
            {
                string f = System.IO.Path.Combine(iconDir, "windows11.png");
                Directory.CreateDirectory(iconDir);
                File.WriteAllBytes(f, Convert.FromBase64String(Win11Png));
                Microsoft.UI.Xaml.Media.Imaging.BitmapImage b = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                b.DecodePixelWidth = 40;
                b.UriSource = new Uri(f);
                win11Icon = b;
            }
            catch { }
            return win11Icon;
        }

        static string IconFile(string key, string path)
        {
            string stamp = "";
            if (!key.StartsWith("pkg:"))
            {
                try { stamp = File.GetLastWriteTimeUtc(path).Ticks.ToString(); } catch { }   // new file version = new icon
            }
            byte[] h = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes("v3|" + key.ToLowerInvariant() + "|" + stamp));
            return System.IO.Path.Combine(iconDir, Convert.ToHexString(h) + ".png");
        }

        async void LoadIcon(string key, string path, string pkg)
        {
            iconAsked.Add(key);
            await iconGate.WaitAsync();
            try
            {
                string file = IconFile(key, path);

                // 1) already saved on disk from an earlier run
                if (!(File.Exists(file) && new FileInfo(file).Length > 0))
                {
                    Directory.CreateDirectory(iconDir);
                    Windows.Storage.Streams.IRandomAccessStream stream = null;

                    // 2) Microsoft Store app: its package logo
                    if (pkg.Length > 0)
                    {
                        try
                        {
                            Windows.Management.Deployment.PackageManager pm = new Windows.Management.Deployment.PackageManager();
                            Windows.ApplicationModel.Package package = pm.FindPackageForUser("", pkg);
                            if (package != null)
                            {
                                IReadOnlyList<Windows.ApplicationModel.Core.AppListEntry> entries = await package.GetAppListEntriesAsync();
                                if (entries.Count > 0)
                                {
                                    Windows.Storage.Streams.RandomAccessStreamReference r =
                                        entries[0].DisplayInfo.GetLogo(new Windows.Foundation.Size(64, 64));
                                    stream = await r.OpenReadAsync();
                                }
                            }
                        }
                        catch { stream = null; }
                    }

                    // 3) normal app: the exe's own icon
                    if (stream == null && path.Length > 0)
                    {
                        try
                        {
                            Windows.Storage.StorageFile sf = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
                            Windows.Storage.FileProperties.StorageItemThumbnail thumb = await sf.GetThumbnailAsync(
                                Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 64,
                                Windows.Storage.FileProperties.ThumbnailOptions.ResizeThumbnail);
                            if (thumb != null && thumb.Size > 0) stream = thumb;
                            else
                            {
                                thumb = await sf.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.SingleItem, 32,
                                    Windows.Storage.FileProperties.ThumbnailOptions.UseCurrentScale);
                                if (thumb != null && thumb.Size > 0) stream = thumb;
                            }
                        }
                        catch { stream = null; }
                    }

                    if (stream == null) { IconFailed(key); return; }   // nothing available right now: try again in a few seconds

                    // many logos are a small picture in a big transparent square: crop to the picture so every icon fills its slot
                    try
                    {
                        Windows.Graphics.Imaging.BitmapDecoder dec = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream);
                        int w = (int)dec.PixelWidth, h = (int)dec.PixelHeight;
                        Windows.Graphics.Imaging.PixelDataProvider pdp = await dec.GetPixelDataAsync(
                            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
                            new Windows.Graphics.Imaging.BitmapTransform(), Windows.Graphics.Imaging.ExifOrientationMode.IgnoreExifOrientation,
                            Windows.Graphics.Imaging.ColorManagementMode.DoNotColorManage);
                        byte[] px = pdp.DetachPixelData();
                        int minX = w, minY = h, maxX = -1, maxY = -1;
                        for (int y = 0; y < h; y++)
                            for (int x = 0; x < w; x++)
                                if (px[(y * w + x) * 4 + 3] > 24)
                                {
                                    if (x < minX) minX = x;
                                    if (x > maxX) maxX = x;
                                    if (y < minY) minY = y;
                                    if (y > maxY) maxY = y;
                                }
                        if (maxX >= minX && maxY >= minY && ((maxX - minX + 1) < w * 0.85 || (maxY - minY + 1) < h * 0.85))
                        {
                            int side = Math.Min(Math.Max(maxX - minX + 1, maxY - minY + 1), Math.Min(w, h));
                            int cx = (minX + maxX) / 2, cy = (minY + maxY) / 2;
                            int x0 = Math.Max(0, Math.Min(w - side, cx - side / 2));
                            int y0 = Math.Max(0, Math.Min(h - side, cy - side / 2));
                            byte[] crop = new byte[side * side * 4];
                            for (int y = 0; y < side; y++)
                                Buffer.BlockCopy(px, ((y0 + y) * w + x0) * 4, crop, y * side * 4, side * 4);
                            Windows.Storage.Streams.InMemoryRandomAccessStream ms = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                            Windows.Graphics.Imaging.BitmapEncoder enc = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(
                                Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId, ms);
                            enc.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, Windows.Graphics.Imaging.BitmapAlphaMode.Straight,
                                (uint)side, (uint)side, 96, 96, crop);
                            await enc.FlushAsync();
                            stream.Dispose();
                            ms.Seek(0);
                            stream = ms;
                        }
                        else stream.Seek(0);
                    }
                    catch { try { stream.Seek(0); } catch { } }

                    using (stream)
                    using (FileStream fs = File.Create(file))
                    {
                        await stream.AsStreamForRead().CopyToAsync(fs);
                    }
                }

                Microsoft.UI.Xaml.Media.Imaging.BitmapImage bmp = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                bmp.DecodePixelWidth = 40;
                bmp.ImageFailed += (s, e) =>
                {
                    try { File.Delete(file); } catch { }        // bad cache file: delete it and make a new one
                    iconCache.Remove(key);
                    IconFailed(key);
                };
                bmp.UriSource = new Uri(file);
                iconCache[key] = bmp;
                Action<string> ready = IconReady;
                if (ready != null) ready(key);
            }
            catch { IconFailed(key); }
            finally { iconGate.Release(); }
        }
    }
}