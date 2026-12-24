using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;

namespace taskywasky
{
    // One line of the Startup apps list.
    public sealed class StartEntry
    {
        public string Name = "", Publisher = "", Command = "", Path = "", Pkg = "", Source = "";
        public bool Enabled = true;
        public string Impact = "Not measured";
        public string ValueName = "", ApprovedKind = "", StoreFamily = "", StoreTask = "";   // where the on/off state lives
        public RegistryHive Hive;                       // for Run entries: which registry hive / view the entry lives in
        public RegistryView View;
        public string FilePath = "";                    // for startup-folder items: the shortcut file
        public string ServiceName = "";                 // for Windows services (Windhawk): the service's name
        public bool Locked;                                                                  // controlled by policy: can't be changed here
        public bool AdminOn;                            // starts as administrator at sign-in (through a scheduled task)
    }

    // Reads the same places Windows 11 (Task Manager / Settings) read startup apps from, switches entries on/off,
    // and can start an entry as administrator at sign-in (without the UAC prompt) through a scheduled task.
    static class StartupInfo
    {
        const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
        const string StoreTasksPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        public static List<StartEntry> Read()
        {
            List<StartEntry> l = ReadAll();
            l.RemoveAll(x => IsHidden(x));   // rows the user removed from the list
            return l;
        }

        // Every entry, including the ones the user removed from the list.
        static List<StartEntry> ReadAll()
        {
            StringBuilder log = new StringBuilder();
            log.AppendLine("startup read " + DateTime.Now);
            List<StartEntry> list = new List<StartEntry>();

            try { ReadRun(RegistryHive.CurrentUser, RegistryView.Registry64, "Run (this user)", "Run", list, log); } catch (Exception e) { log.AppendLine("HKCU Run failed: " + e.Message); }
            try { ReadRun(RegistryHive.LocalMachine, RegistryView.Registry64, "Run (all users)", "Run", list, log); } catch (Exception e) { log.AppendLine("HKLM Run failed: " + e.Message); }
            try { ReadRun(RegistryHive.LocalMachine, RegistryView.Registry32, "Run (all users, 32-bit)", "Run32", list, log); } catch (Exception e) { log.AppendLine("HKLM Run32 failed: " + e.Message); }
            try { ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Startup folder (this user)", list, log); } catch (Exception e) { log.AppendLine("user folder failed: " + e.Message); }
            try { ReadFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), "Startup folder (all users)", list, log); } catch (Exception e) { log.AppendLine("common folder failed: " + e.Message); }
            try { ReadStoreTasks(list, log); } catch (Exception e) { log.AppendLine("store tasks failed: " + e.Message); }

            try { ReadWindhawk(list, log); } catch (Exception e) { log.AppendLine("windhawk failed: " + e.Message); }
            try { ApplyAdminTasks(list, log); } catch (Exception e) { log.AppendLine("admin tasks failed: " + e.Message); }

            Dictionary<string, double[]> impact = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
            try { impact = ReadImpact(log); } catch (Exception e) { log.AppendLine("impact failed: " + e.Message); }

            foreach (StartEntry s in list)
            {
                if (!s.Enabled) { s.Impact = "None"; continue; }
                double[] m;
                if (s.Path.Length > 0 && impact.TryGetValue(System.IO.Path.GetFileName(s.Path), out m))
                {
                    double cpuMs = m[0] / 1000.0, disk = m[1];
                    if (cpuMs > 1000 || disk > 3000000) s.Impact = "High";
                    else if (cpuMs < 300 && disk < 300000) s.Impact = "Low";
                    else s.Impact = "Medium";
                }
                else s.Impact = "Not measured";
            }

            foreach (StartEntry s in list)
                log.AppendLine("entry: [" + s.Source + "] " + s.Name + " | " + (s.Enabled ? "enabled" : "disabled") + " | " + s.Impact + " | " + s.Publisher + " | " + s.Command);

            try
            {
                string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky");
                Directory.CreateDirectory(dir);
                File.WriteAllText(System.IO.Path.Combine(dir, "startup-diag.txt"), log.ToString());
            }
            catch { }
            return list;
        }

        // ---- enabled / disabled: the StartupApproved keys (first byte: even = enabled, odd = disabled); no value = enabled ----
        static bool? Approved(string valueName, string kind, StringBuilder log)
        {
            bool? result = null;
            RegistryHive[] hives = new RegistryHive[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine };
            foreach (RegistryHive hive in hives)
            {
                try
                {
                    using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64))
                    using (RegistryKey k = bk.OpenSubKey(ApprovedPath + kind))
                    {
                        if (k == null) continue;
                        byte[] b = k.GetValue(valueName) as byte[];
                        if (b == null || b.Length == 0) continue;
                        result = (b[0] & 1) == 0;
                        log.AppendLine("approved " + hive + "\\" + kind + "\\" + valueName + " = " + BitConverter.ToString(b));
                        if (hive == RegistryHive.CurrentUser) return result;   // the user's own setting wins
                    }
                }
                catch { }
            }
            return result;
        }

        static void ReadRun(RegistryHive hive, RegistryView view, string source, string approvedKind, List<StartEntry> list, StringBuilder log)
        {
            using (RegistryKey bk = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey run = bk.OpenSubKey(RunPath))
            {
                if (run == null) return;
                foreach (string name in run.GetValueNames())
                {
                    if (name.Length == 0) continue;
                    string cmd = Convert.ToString(run.GetValue(name)) ?? "";
                    bool? ok = Approved(name, approvedKind, log);
                    StartEntry en = Make(name, cmd, source, ok ?? true);
                    en.ValueName = name; en.ApprovedKind = approvedKind; en.Hive = hive; en.View = view;
                    list.Add(en);
                }
            }
        }

        static void ReadFolder(string folder, string source, List<StartEntry> list, StringBuilder log)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (string f in Directory.GetFiles(folder))
            {
                string file = System.IO.Path.GetFileName(f);
                if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string target = f, args = "";
                if (f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) ResolveLink(f, out target, out args);
                bool? ok = Approved(file, "StartupFolder", log);
                StartEntry e = Make(System.IO.Path.GetFileNameWithoutExtension(f), "\"" + target + "\" " + args, source, ok ?? true);
                if (e.Path.Length == 0) e.Path = target;
                e.ValueName = file; e.ApprovedKind = "StartupFolder"; e.FilePath = f;
                list.Add(e);
            }
        }

        // Microsoft Store apps that ask to start with Windows (state kept per user by Windows)
        static void ReadStoreTasks(List<StartEntry> list, StringBuilder log)
        {
            using (RegistryKey root = Registry.CurrentUser.OpenSubKey(StoreTasksPath))
            {
                if (root == null) { log.AppendLine("no SystemAppData key"); return; }
                foreach (string family in root.GetSubKeyNames())
                {
                    using (RegistryKey fk = root.OpenSubKey(family))
                    {
                        if (fk == null) continue;
                        foreach (string task in fk.GetSubKeyNames())
                        {
                            using (RegistryKey tk = fk.OpenSubKey(task))
                            {
                                if (tk == null) continue;
                                object st = tk.GetValue("State");
                                log.AppendLine("store key " + family + "\\" + task + " State=" + (st == null ? "(none)" : st.ToString()));
                                if (st == null) continue;
                                int state;
                                try { state = Convert.ToInt32(st); } catch { continue; }

                                StartEntry e = new StartEntry();
                                e.Name = task; e.Source = "Microsoft Store app";
                                e.StoreFamily = family; e.StoreTask = task;
                                e.Locked = state == 3 || state == 4;      // by policy
                                e.Enabled = state == 2 || state == 4;     // 2 = enabled, 4 = enabled by policy; 0 / 1 / 3 = disabled
                                try
                                {
                                    Windows.Management.Deployment.PackageManager pm = new Windows.Management.Deployment.PackageManager();
                                    foreach (Windows.ApplicationModel.Package p in pm.FindPackagesForUser("", family))
                                    {
                                        if (!string.IsNullOrEmpty(p.DisplayName)) e.Name = p.DisplayName;
                                        e.Publisher = p.PublisherDisplayName ?? "";
                                        e.Pkg = p.Id.FullName;
                                        break;
                                    }
                                }
                                catch (Exception ex) { log.AppendLine("package lookup failed for " + family + ": " + ex.Message); }
                                list.Add(e);
                            }
                        }
                    }
                }
            }
        }

        // ---- Windhawk: it starts through a Windows service, not a Run key. Shown only if that service exists. ----
        // One registry key is opened (a fraction of a millisecond); nothing else is scanned. Shown read-only: changed in the Windhawk app.
        static void ReadWindhawk(List<StartEntry> list, StringBuilder log)
        {
            using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Windhawk"))
            {
                if (k == null) { log.AppendLine("windhawk service: not installed"); return; }
                string image = Convert.ToString(k.GetValue("ImagePath")) ?? "";
                object st = k.GetValue("Start");
                bool auto = st != null && Convert.ToInt32(st) == 2;     // 2 = automatic; 3 = manual; 4 = disabled
                log.AppendLine("windhawk service: " + image + " | start=" + (st == null ? "(none)" : st.ToString()));
                StartEntry e = Make("Windhawk", image, "Windows service", auto);
                e.ValueName = "Windhawk"; e.ServiceName = "Windhawk";
                list.Add(e);
            }
        }

        // ---- switching on / off ----
        // Run entries and startup-folder items: the user's own StartupApproved value (what Task Manager writes).
        // Entries set to run as administrator: the scheduled task is switched on/off instead.
        // Store apps: the "State" value Windows keeps for the app's startup task.
        // Returns "" on success, otherwise the reason it failed.
        public static string SetEnabled(StartEntry e, bool enable)
        {
            try
            {
                if (e.Locked) return "controlled by policy";
                if (e.AdminOn) return SetTaskEnabled(e, enable);
                if (e.ApprovedKind.Length > 0 && e.ValueName.Length > 0)
                {
                    WriteApproved(e, enable);
                    return "";
                }
                if (e.StoreFamily.Length > 0)
                {
                    using (RegistryKey tk = Registry.CurrentUser.OpenSubKey(StoreTasksPath + "\\" + e.StoreFamily + "\\" + e.StoreTask, true))
                    {
                        if (tk == null) return "startup task not found";
                        tk.SetValue("State", enable ? 2 : 1, RegistryValueKind.DWord);
                    }
                    return "";
                }
                return "this entry can't be changed";
            }
            catch (Exception ex) { return ex.Message; }
        }

        static void WriteApproved(StartEntry e, bool enable)
        {
            using (RegistryKey bk = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
            using (RegistryKey k = bk.CreateSubKey(ApprovedPath + e.ApprovedKind))
            {
                byte[] b = new byte[12];
                if (enable) b[0] = 2;
                else
                {
                    b[0] = 3;
                    BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(b, 4);   // when it was turned off
                }
                k.SetValue(e.ValueName, b, RegistryValueKind.Binary);
            }
        }

        // The state as it is right now (null if it can't be read).
        public static bool? Check(StartEntry e)
        {
            try
            {
                if (e.AdminOn) return TaskEnabled(e);
                if (e.ApprovedKind.Length > 0) return Approved(e.ValueName, e.ApprovedKind, new StringBuilder()) ?? true;
                if (e.StoreFamily.Length > 0)
                {
                    using (RegistryKey tk = Registry.CurrentUser.OpenSubKey(StoreTasksPath + "\\" + e.StoreFamily + "\\" + e.StoreTask))
                    {
                        if (tk == null) return null;
                        object st = tk.GetValue("State");
                        if (st == null) return null;
                        int n = Convert.ToInt32(st);
                        return n == 2 || n == 4;
                    }
                }
            }
            catch { }
            return null;
        }

        // ---- run as administrator at sign-in ----
        // Windows won't start an elevated program from the normal start-up list without a UAC prompt. A scheduled task
        // set to "run with highest privileges" at sign-in does it silently. One task per entry, in the folder "taskywasky".
        // While it is on, the normal start-up entry is switched off so the program isn't started twice.
        const string TaskFolder = "taskywasky";

        static string TasksDir()
        {
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Tasks", TaskFolder);
        }

        static string TaskNameOf(StartEntry e)
        {
            byte[] h = SHA1.HashData(Encoding.UTF8.GetBytes(KeyOf(e)));
            string id = BitConverter.ToString(h, 0, 4).Replace("-", "").ToLowerInvariant();
            string safe = e.ValueName.Length > 0 ? e.ValueName : e.Name;
            foreach (char c in System.IO.Path.GetInvalidFileNameChars()) safe = safe.Replace(c, '_');
            if (safe.Length > 40) safe = safe.Substring(0, 40);
            return safe.Trim() + "-" + id;
        }

        // null = there is no task; otherwise whether it is switched on.
        static bool? TaskEnabled(StartEntry e)
        {
            try
            {
                string f = System.IO.Path.Combine(TasksDir(), TaskNameOf(e));
                if (!File.Exists(f)) return null;
                XDocument d = XDocument.Load(f);
                XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
                XElement en = null;
                if (d.Root != null)
                {
                    XElement st = d.Root.Element(ns + "Settings");
                    if (st != null) en = st.Element(ns + "Enabled");
                }
                return en == null || !string.Equals(en.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase);
            }
            catch { return null; }
        }

        static void ApplyAdminTasks(List<StartEntry> list, StringBuilder log)
        {
            foreach (StartEntry e in list)
            {
                if (e.StoreFamily.Length > 0 || e.ServiceName.Length > 0) continue;
                bool? on = TaskEnabled(e);
                if (on == null) continue;
                e.AdminOn = true;
                e.Enabled = on.Value;
                log.AppendLine("admin task for " + e.Name + ": " + (on.Value ? "enabled" : "disabled"));
            }
        }

        static string Schtasks(string args, out bool ok)
        {
            ProcessStartInfo psi = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args);
            psi.CreateNoWindow = true;
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            using (Process p = Process.Start(psi))
            {
                string o = p.StandardOutput.ReadToEnd();
                string er = p.StandardError.ReadToEnd();
                p.WaitForExit(20000);
                ok = p.HasExited && p.ExitCode == 0;
                return (er + " " + o).Trim();
            }
        }

        static string SetTaskEnabled(StartEntry e, bool enable)
        {
            bool ok;
            string msg = Schtasks("/Change /TN \"" + TaskFolder + "\\" + TaskNameOf(e) + "\" " + (enable ? "/ENABLE" : "/DISABLE"), out ok);
            return ok ? "" : (msg.Length > 0 ? msg : "the scheduled task could not be changed");
        }

        // "C:\Program Files\X\x.exe" --flag   ->   exe = C:\Program Files\X\x.exe, args = --flag
        static void SplitCommand(string command, out string exe, out string args)
        {
            string c = Environment.ExpandEnvironmentVariables((command ?? "").Trim());
            exe = ExeFromCommand(c);
            args = "";
            if (exe.Length == 0) return;
            int i = c.IndexOf(exe, StringComparison.OrdinalIgnoreCase);
            if (i < 0) return;
            string rest = c.Substring(i + exe.Length);
            if (rest.StartsWith("\"")) rest = rest.Substring(1);
            args = rest.Trim();
        }

        // The .ahk script a command runs, or "" if it isn't an AutoHotkey command.
        static string AhkScript(string command)
        {
            Match m = Regex.Match(command ?? "", "([A-Za-z]:\\\\[^\"<>|?*]*?\\.ahk)", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : "";
        }

        static string TaskXml(string key, string user, string exe, string args, string dir, bool enabled)
        {
            Func<string, string> E = delegate (string t) { return System.Security.SecurityElement.Escape(t) ?? ""; };
            StringBuilder sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n");
            sb.Append("<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n");
            sb.Append("  <RegistrationInfo><Description>" + E("taskywasky|" + key) + "</Description></RegistrationInfo>\r\n");
            sb.Append("  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + E(user) + "</UserId><Delay>PT5S</Delay></LogonTrigger></Triggers>\r\n");
            sb.Append("  <Principals><Principal id=\"Author\"><UserId>" + E(user) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n");
            sb.Append("  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>"
                    + "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable>"
                    + "<RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>" + (enabled ? "true" : "false")
                    + "</Enabled><Hidden>false</Hidden><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>7</Priority></Settings>\r\n");
            sb.Append("  <Actions Context=\"Author\"><Exec><Command>" + E(exe) + "</Command>"
                    + (args.Length > 0 ? "<Arguments>" + E(args) + "</Arguments>" : "")
                    + (dir.Length > 0 ? "<WorkingDirectory>" + E(dir) + "</WorkingDirectory>" : "")
                    + "</Exec></Actions>\r\n");
            sb.Append("</Task>");
            return sb.ToString();
        }

        // Switches "start as administrator" on or off for an entry. Returns "" on success, otherwise the reason it failed.
        public static string SetAdmin(StartEntry e, bool want)
        {
            try
            {
                if (e.StoreFamily.Length > 0) return "Store apps can't be changed here";
                if (e.ServiceName.Length > 0) return "Windhawk is a service and can't be changed here";
                if (e.Locked) return "controlled by policy";
                string tn = TaskFolder + "\\" + TaskNameOf(e);
                bool ok;
                string msg;

                if (want)
                {
                    string exe, args;
                    SplitCommand(e.Command, out exe, out args);
                    if (exe.Length == 0 || !File.Exists(exe)) return "can't find the program to start";
                    string script = AhkScript(e.Command);
                    string dir = script.Length > 0 ? (System.IO.Path.GetDirectoryName(script) ?? "") : (System.IO.Path.GetDirectoryName(exe) ?? "");
                    string user = System.Security.Principal.WindowsIdentity.GetCurrent().Name;

                    string tmp = System.IO.Path.Combine(DataDir(), "task-" + Guid.NewGuid().ToString("N") + ".xml");
                    File.WriteAllText(tmp, TaskXml(KeyOf(e), user, exe, args, dir, e.Enabled), Encoding.Unicode);
                    try { msg = Schtasks("/Create /TN \"" + tn + "\" /XML \"" + tmp + "\" /F", out ok); }
                    finally { try { File.Delete(tmp); } catch { } }
                    if (!ok) return msg.Length > 0 ? msg : "the scheduled task could not be created";

                    if (e.ApprovedKind.Length > 0 && e.ValueName.Length > 0) WriteApproved(e, false);   // the normal entry must not start it a second time
                    e.AdminOn = true;
                }
                else
                {
                    msg = Schtasks("/Delete /TN \"" + tn + "\" /F", out ok);
                    if (!ok && TaskEnabled(e) != null) return msg.Length > 0 ? msg : "the scheduled task could not be removed";

                    if (e.ApprovedKind.Length > 0 && e.ValueName.Length > 0) WriteApproved(e, e.Enabled);   // the normal entry takes over again
                    e.AdminOn = false;
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        // Whether the entry currently starts as administrator (reads the scheduled task).
        public static bool CheckAdmin(StartEntry e)
        {
            return TaskEnabled(e) != null;
        }

        // ---- hiding rows and adding programs ----
        static string DataDir()
        {
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky");
            Directory.CreateDirectory(dir);
            return dir;
        }

        // Rows the user removed from the list. Nothing is changed in Windows: the row is just not shown.
        // One line per row in %LOCALAPPDATA%\taskywasky\hidden-startup.txt (delete a line to bring a row back).
        static readonly HashSet<string> hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool hiddenLoaded;

        static string KeyOf(StartEntry e)
        {
            if (e.StoreFamily.Length > 0) return "store|" + e.StoreFamily + "|" + e.StoreTask;
            return e.Source + "|" + e.ValueName;
        }

        static string HiddenFile() { return System.IO.Path.Combine(DataDir(), "hidden-startup.txt"); }

        static void LoadHidden()
        {
            if (hiddenLoaded) return;
            hiddenLoaded = true;
            try
            {
                string f = HiddenFile();
                if (File.Exists(f)) foreach (string line in File.ReadAllLines(f)) if (line.Length > 0) hidden.Add(line);
            }
            catch { }
        }

        static bool IsHidden(StartEntry e)
        {
            lock (hidden) { LoadHidden(); return hidden.Contains(KeyOf(e)); }
        }

        // Returns "" on success, otherwise the reason it failed.
        public static string Hide(StartEntry e)
        {
            try
            {
                lock (hidden)
                {
                    LoadHidden();
                    if (hidden.Add(KeyOf(e))) File.AppendAllText(HiddenFile(), KeyOf(e) + Environment.NewLine);
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        static void Unhide(string key)
        {
            try
            {
                lock (hidden)
                {
                    LoadHidden();
                    if (hidden.Remove(key)) File.WriteAllLines(HiddenFile(), hidden);
                }
            }
            catch { }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryStringW(uint flags, int str, string assoc, string extra, StringBuilder output, ref uint len);

        // The command Windows uses to open a .ahk file, with the script filled in (null if AutoHotkey isn't installed).
        static string AhkCommand(string script)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint len = 1024;
            if (AssocQueryStringW(0, 1, ".ahk", "open", sb, ref len) != 0) return null;   // 1 = ASSOCSTR_COMMAND
            string c = sb.ToString();
            if (c.Length == 0) return null;
            c = c.Replace("%*", "").Replace("%L", "%1");
            if (c.Contains("\"%1\"")) c = c.Replace("%1", script);
            else c = c.Replace("%1", "\"" + script + "\"");
            return c.Trim();
        }

        // ---- duplicates ----
        // The program or script an entry starts, as one comparable text (empty if unknown).
        static string TargetKey(string command, string path)
        {
            string cmd = Environment.ExpandEnvironmentVariables(command ?? "");
            string ahk = AhkScript(cmd);
            string k = ahk.Length > 0 ? ahk : (path ?? "");
            if (k.Length == 0) return "";
            try { k = System.IO.Path.GetFullPath(k); } catch { }
            return k.ToLowerInvariant();
        }

        // The entry (shown or removed from the list) that already starts this program or script, or null.
        public static StartEntry FindDuplicate(string file)
        {
            string want = TargetKey("", file);
            if (want.Length == 0) return null;
            foreach (StartEntry e in ReadAll())
                if (TargetKey(e.Command, e.Path) == want) return e;
            return null;
        }

        public static bool IsHiddenRow(StartEntry e) { return IsHidden(e); }

        // Shows a removed row in the list again.
        public static void Restore(StartEntry e) { Unhide(KeyOf(e)); }

        // Makes a program or AutoHotkey script start with Windows for this user (a Run entry), switched on.
        // Returns "" on success, otherwise the reason it failed.
        public static string AddExe(string exePath)
        {
            try
            {
                if (!File.Exists(exePath)) return "file not found";
                string command = "\"" + exePath + "\"";
                if (string.Equals(System.IO.Path.GetExtension(exePath), ".ahk", StringComparison.OrdinalIgnoreCase))
                {
                    command = AhkCommand(exePath);
                    if (command == null) return "AutoHotkey doesn't seem to be installed";
                }
                string baseName = System.IO.Path.GetFileNameWithoutExtension(exePath);
                using (RegistryKey bk = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64))
                using (RegistryKey run = bk.CreateSubKey(RunPath))
                {
                    string name = baseName;
                    int n = 2;
                    while (run.GetValue(name) != null) name = baseName + " (" + (n++) + ")";
                    run.SetValue(name, command, RegistryValueKind.String);
                    Unhide("Run (this user)|" + name);   // in case a hidden row used the same name

                    using (RegistryKey ak = bk.CreateSubKey(ApprovedPath + "Run"))
                    {
                        byte[] b = new byte[12];
                        b[0] = 2;
                        ak.SetValue(name, b, RegistryValueKind.Binary);
                    }
                }
                return "";
            }
            catch (Exception ex) { return ex.Message; }
        }

        static StartEntry Make(string name, string command, string source, bool enabled)
        {
            StartEntry e = new StartEntry();
            e.Name = name; e.Command = command; e.Source = source; e.Enabled = enabled;
            e.Path = ExeFromCommand(command);
            if (e.Path.Length > 0 && File.Exists(e.Path))
            {
                try
                {
                    FileVersionInfo vi = FileVersionInfo.GetVersionInfo(e.Path);
                    string d = !string.IsNullOrWhiteSpace(vi.FileDescription) ? vi.FileDescription.Trim() : (vi.ProductName ?? "").Trim();
                    if (d.Length > 0 && d.IndexOf("Operating System", StringComparison.OrdinalIgnoreCase) < 0) e.Name = d;
                    e.Publisher = (vi.CompanyName ?? "").Trim();
                }
                catch { }
            }
            string ahk = AhkScript(command);
            if (ahk.Length > 0)
                e.Name = System.IO.Path.GetFileNameWithoutExtension(ahk);   // an AutoHotkey script: show the script's name (whichever launcher starts it)
            return e;
        }

        // "C:\Program Files\X\x.exe" --flag   ->   C:\Program Files\X\x.exe
        static string ExeFromCommand(string cmd)
        {
            cmd = Environment.ExpandEnvironmentVariables((cmd ?? "").Trim());
            if (cmd.Length == 0) return "";
            if (cmd[0] == '"')
            {
                int q = cmd.IndexOf('"', 1);
                return q > 1 ? cmd.Substring(1, q - 1) : cmd.Substring(1);
            }
            if (File.Exists(cmd)) return cmd;
            int sp = cmd.IndexOf(' ');
            while (sp > 0)
            {
                string cand = cmd.Substring(0, sp);
                if (File.Exists(cand)) return cand;
                sp = cmd.IndexOf(' ', sp + 1);
            }
            int ext = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return ext > 0 ? cmd.Substring(0, ext + 4) : cmd;
        }

        // ---- shortcut (.lnk) targets ----
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr fd, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder icon, int cch, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
        interface IPersistFile
        {
            void GetClassID(out Guid id);
            [PreserveSig] int IsDirty();
            void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
            void Save([MarshalAs(UnmanagedType.LPWStr)] string file, bool remember);
            void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
            void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
        }

        static void ResolveLink(string lnk, out string target, out string args)
        {
            target = lnk; args = "";
            try
            {
                IShellLinkW link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                StringBuilder p = new StringBuilder(1024), a = new StringBuilder(2048);
                link.GetPath(p, p.Capacity, IntPtr.Zero, 0);
                link.GetArguments(a, a.Capacity);
                if (p.Length > 0) target = p.ToString();
                args = a.ToString();
            }
            catch { }
        }

        // ---- startup impact: Windows' own measurement of your last sign-ins (needs administrator, which this app is) ----
        static Dictionary<string, double[]> ReadImpact(StringBuilder log)
        {
            Dictionary<string, double[]> sums = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);   // exe name -> { cpu microseconds, disk bytes }
            string dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"System32\wdi\LogFiles\StartupInfo");
            string sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "";
            if (!Directory.Exists(dir)) { log.AppendLine("no StartupInfo folder"); return sums; }

            FileInfo best = null;
            foreach (string f in Directory.GetFiles(dir, sid + "_StartupInfo*.xml"))
            {
                FileInfo fi = new FileInfo(f);
                if (best == null || fi.LastWriteTimeUtc > best.LastWriteTimeUtc) best = fi;
            }
            if (best == null) { log.AppendLine("no StartupInfo file for " + sid); return sums; }
            if (best.Length > 16 * 1024 * 1024) { log.AppendLine("StartupInfo file too big"); return sums; }
            log.AppendLine("impact file: " + best.Name + " (" + best.Length + " bytes, " + best.LastWriteTime + ")");

            XDocument doc;
            using (FileStream fs = new FileStream(best.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader sr = new StreamReader(fs, Encoding.Unicode, true))
                doc = XDocument.Load(sr);

            string head = doc.ToString();
            log.AppendLine("impact file start: " + head.Substring(0, Math.Min(1500, head.Length)).Replace("\r", " ").Replace("\n", " "));

            int records = 0;
            foreach (XElement e in doc.Descendants())
            {
                string path = null;
                double cpu = -1, disk = -1;

                foreach (XAttribute at in e.Attributes()) Pick(at.Name.LocalName, at.Value, null, ref path, ref cpu, ref disk);
                foreach (XElement ch in e.Elements()) if (!ch.HasElements) Pick(ch.Name.LocalName, ch.Value, ch, ref path, ref cpu, ref disk);

                if (path == null || (cpu < 0 && disk < 0)) continue;
                string exe = System.IO.Path.GetFileName(path.Trim());
                if (exe.Length == 0) continue;
                double[] m;
                if (!sums.TryGetValue(exe, out m)) { m = new double[2]; sums[exe] = m; }
                if (cpu > 0) m[0] += cpu;
                if (disk > 0) m[1] += disk;
                records++;
            }
            log.AppendLine("impact records read: " + records + " (programs: " + sums.Count + ")");
            return sums;
        }

        // Tolerant field picker (the file's exact layout is not documented).
        static void Pick(string key, string value, XElement el, ref string path, ref double cpu, ref double disk)
        {
            string k = key.ToLowerInvariant();
            if (value == null) return;
            if (path == null && (k.Contains("path") || k.Contains("imagename") || k == "image" || (k == "name" && value.IndexOf('\\') >= 0)))
            {
                path = value;
                return;
            }
            double v;
            if (k.Contains("cpu") && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
            {
                string units = el == null ? "" : ((string)el.Attribute("Units") ?? "").ToLowerInvariant();
                cpu = units == "ms" ? v * 1000.0 : v;      // microseconds
                return;
            }
            if ((k.Contains("disk") || k.Contains("iobyte")) && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v))
                disk = v;                                  // bytes
        }
    }
}