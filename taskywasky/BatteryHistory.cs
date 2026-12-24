using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace taskywasky
{
    public sealed class BatterySample
    {
        public DateTime Time;
        public double Percent;
        public bool Ac;               // plugged in at that moment
        public string State = "";     // "active", "standby", "sleep" or ""
        public double DurSec = -1;    // how long Windows says this state lasted (-1 = unknown)
    }

    public sealed class AppEnergy
    {
        public string Name = "";
        public DateTime? Time;
        public double Energy;
        public string Desc = "";
    }

    // Loads battery history and per-app energy from Windows' own tools (powercfg).
    static class BatteryHistory
    {
        public static string Folder
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky");
            }
        }

        public sealed class Result
        {
            public List<BatterySample> Samples = new List<BatterySample>();
            public List<AppEnergy> Apps = new List<AppEnergy>();
            public string SamplesError = "";
            public string AppsError = "";
        }

        public static Result Load(double fullMwhHint)
        {
            Result r = new Result();
            try { Directory.CreateDirectory(Folder); } catch { }
            Task t1 = Task.Run(() => LoadSamples(r, fullMwhHint));
            Task t2 = Task.Run(() => LoadApps(r));
            Task.WaitAll(t1, t2);
            return r;
        }

        static bool RunPowercfg(string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powercfg.exe", args);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    Task<string> so = p.StandardOutput.ReadToEndAsync();
                    Task<string> se = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        try { p.Kill(); } catch { }
                        return false;
                    }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        static string FindKey(Dictionary<string, string> d, params string[] names)
        {
            foreach (string n in names) if (d.ContainsKey(n)) return n;
            return null;
        }

        // ---------------- Battery levels (powercfg /batteryreport) ----------------

        static void LoadSamples(Result r, double fullHint)
        {
            try
            {
                string xml = Path.Combine(Folder, "batteryreport.xml");
                bool fresh = File.Exists(xml) && (DateTime.Now - File.GetLastWriteTime(xml)).TotalMinutes < 10;
                if (!fresh)
                {
                    try { if (File.Exists(xml)) File.Delete(xml); } catch { }

                    RunPowercfg("/batteryreport /xml /output \"" + xml + "\" /duration 7", 90000);
                    if (!File.Exists(xml))
                        RunPowercfg("/batteryreport /xml /output \"" + xml + "\" /duration 3", 90000);
                }
                if (!File.Exists(xml)) { r.SamplesError = "powercfg did not create a battery report"; return; }

                XDocument doc = XDocument.Load(xml);
                List<BatterySample> list = new List<BatterySample>();
                List<string> seenStates = new List<string>();

                foreach (XElement e in doc.Descendants())
                {
                    Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (XAttribute a in e.Attributes()) d[a.Name.LocalName] = a.Value;
                    foreach (XElement ch in e.Elements())
                        if (!ch.HasElements && !d.ContainsKey(ch.Name.LocalName)) d[ch.Name.LocalName] = ch.Value;
                    if (d.Count < 2) continue;

                    string tk = FindKey(d, "LocalTimestamp", "Timestamp", "StartTime", "Start", "Time", "Date");
                    if (tk == null) continue;

                    string ck = FindKey(d, "ChargeCapacity", "RemainingCapacity", "Capacity");
                    if (ck == null)
                    {
                        foreach (string k in d.Keys)
                        {
                            string kl = k.ToLowerInvariant();
                            if (kl.Contains("capacity") && !kl.Contains("full") && !kl.Contains("design")) { ck = k; break; }
                        }
                    }
                    if (ck == null) continue;

                    DateTime t;
                    if (!DateTime.TryParse(d[tk], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out t)) continue;
                    if (t.Kind == DateTimeKind.Utc) t = t.ToLocalTime();

                    double cap;
                    if (!double.TryParse(d[ck], NumberStyles.Float, CultureInfo.InvariantCulture, out cap)) continue;
                    if (cap <= 0) continue;   // a 0 reading is a missing value, not an empty battery

                    double full = 0;
                    string fk = FindKey(d, "FullChargeCapacity", "FullChargedCapacity");
                    if (fk == null)
                    {
                        foreach (string k in d.Keys)
                        {
                            string kl = k.ToLowerInvariant();
                            if (kl.Contains("full") && kl.Contains("capacity")) { fk = k; break; }
                        }
                    }
                    if (fk != null) double.TryParse(d[fk], NumberStyles.Float, CultureInfo.InvariantCulture, out full);
                    if (full <= 0) full = fullHint;

                    double pct;
                    if (full > 0) pct = cap / full * 100.0;
                    else if (cap <= 100) pct = cap;
                    else continue;
                    if (pct <= 0.5) continue;
                    if (pct > 100) pct = 100;

                    bool ac = false;
                    string ak = FindKey(d, "Ac", "PowerSource", "Source", "OnAc", "Plugged");
                    if (ak != null)
                    {
                        string v = d[ak].Trim().ToLowerInvariant();
                        ac = v == "1" || v == "true" || v == "yes" || v == "mains" || v.StartsWith("ac");
                    }

                    string state = "";
                    foreach (KeyValuePair<string, string> kv in d)
                    {
                        if (kv.Key == tk) continue;
                        string v = kv.Value.ToLowerInvariant().Replace(" ", "").Replace("_", "");
                        if (v.Contains("standby")) { state = "standby"; break; }
                        if (v.Contains("suspend") || v.Contains("sleep") || v.Contains("hibern")) { state = "sleep"; break; }
                        if (v == "active" || v.Contains("active")) { state = "active"; break; }
                    }
                    if (state.Length > 0 && !seenStates.Contains(state)) seenStates.Add(state);

                    double dur = -1;
                    string dk = FindKey(d, "Duration", "DurationSeconds", "Length");
                    if (dk != null)
                    {
                        string dv = d[dk].Trim();
                        double secs;
                        if (double.TryParse(dv, NumberStyles.Float, CultureInfo.InvariantCulture, out secs)) dur = secs;
                        else { try { dur = System.Xml.XmlConvert.ToTimeSpan(dv).TotalSeconds; } catch { } }
                    }

                    BatterySample s = new BatterySample();
                    s.Time = t;
                    s.Percent = pct;
                    s.Ac = ac;
                    s.State = state;
                    s.DurSec = dur;
                    list.Add(s);
                }

                list.Sort((x, y) => x.Time.CompareTo(y.Time));

                // remove exact duplicates
                List<BatterySample> clean = new List<BatterySample>();
                foreach (BatterySample s in list)
                {
                    if (clean.Count > 0)
                    {
                        BatterySample last = clean[clean.Count - 1];
                        if (last.Time == s.Time && last.Percent == s.Percent) continue;
                    }
                    clean.Add(s);
                }

                // If the newest sample is in the future, the report was in UTC without a marker: convert.
                DateTime now = DateTime.Now;
                if (clean.Count > 0 && clean[clean.Count - 1].Time > now.AddMinutes(20))
                {
                    TimeSpan off = TimeZoneInfo.Local.GetUtcOffset(now);
                    foreach (BatterySample s in clean) s.Time = s.Time + off;
                }

                r.Samples = clean;
                try
                {
                    StringBuilder dg = new StringBuilder();
                    dg.AppendLine("samples: " + clean.Count + "   states seen: " + string.Join(",", seenStates));
                    for (int i = Math.Max(0, clean.Count - 8); i < clean.Count; i++)
                        dg.AppendLine(clean[i].Time.ToString("s") + "  " + clean[i].Percent.ToString("0.0") + "%  ac=" + clean[i].Ac
                                      + "  state=" + clean[i].State + "  dur=" + clean[i].DurSec);
                    File.WriteAllText(Path.Combine(Folder, "diag.txt"), dg.ToString());
                }
                catch { }
                if (clean.Count < 2)
                    r.SamplesError = "couldn't find battery levels in the report (found " + clean.Count + "). File: " + xml;
            }
            catch (Exception ex)
            {
                r.SamplesError = ex.Message;
            }
        }

        // ---------------- Per-app energy (powercfg /srumutil) ----------------

        static void LoadApps(Result r)
        {
            try
            {
                string csv = Path.Combine(Folder, "srumutil.csv");
                bool freshCsv = File.Exists(csv) && (DateTime.Now - File.GetLastWriteTime(csv)).TotalMinutes < 10;
                if (!freshCsv)
                {
                    try { if (File.Exists(csv)) File.Delete(csv); } catch { }
                    RunPowercfg("/srumutil /output \"" + csv + "\" /csv", 120000);
                }
                if (!File.Exists(csv)) { r.AppsError = "powercfg /srumutil did not create a file (it needs administrator)"; return; }

                string[] lines = File.ReadAllLines(csv);
                int h = -1;
                List<string> header = null;
                for (int i = 0; i < lines.Length && i < 20; i++)
                {
                    List<string> f = SplitCsv(lines[i]);
                    if (f.Count >= 3) { header = f; h = i; break; }
                }
                if (header == null) { r.AppsError = "srumutil file is empty. File: " + csv; return; }

                int appIdx = -1, timeIdx = -1;
                List<int> energyIdx = new List<int>();
                string[] appNames = { "appid", "app id", "application", "app name", "appname", "application name", "applicationname", "app" };
                for (int c = 0; c < header.Count && appIdx < 0; c++)
                {
                    string hl = header[c].Trim().ToLowerInvariant();
                    foreach (string n in appNames) if (hl == n) { appIdx = c; break; }
                }
                for (int c = 0; c < header.Count; c++)
                {
                    string hl = header[c].Trim().ToLowerInvariant();
                    if (appIdx < 0 && hl.Contains("app")) appIdx = c;
                    if (timeIdx < 0 && (hl.Contains("timestamp") || hl == "time" || hl == "start time" || hl == "date")) timeIdx = c;
                    if (hl.Contains("energy") && !hl.Contains("charge")) energyIdx.Add(c);
                }
                if (appIdx < 0 || energyIdx.Count == 0)
                {
                    r.AppsError = "couldn't recognize the srumutil columns (" + string.Join(", ", header) + "). File: " + csv;
                    return;
                }

                List<AppEnergy> apps = new List<AppEnergy>();
                for (int i = h + 1; i < lines.Length; i++)
                {
                    if (lines[i].Length == 0) continue;
                    List<string> f = SplitCsv(lines[i]);
                    if (f.Count <= appIdx) continue;

                    double e = 0;
                    foreach (int c in energyIdx)
                    {
                        double v;
                        if (c < f.Count && double.TryParse(f[c], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) e += v;
                    }
                    if (e <= 0) continue;

                    AppEnergy a = new AppEnergy();
                    a.Name = CleanName(f[appIdx]);
                    a.Desc = Describe(f[appIdx], a.Name);
                    a.Energy = e;
                    if (timeIdx >= 0 && timeIdx < f.Count)
                    {
                        DateTime t;
                        if (DateTime.TryParse(f[timeIdx], CultureInfo.CurrentCulture, DateTimeStyles.None, out t) ||
                            DateTime.TryParse(f[timeIdx], CultureInfo.InvariantCulture, DateTimeStyles.None, out t))
                            a.Time = t;
                    }
                    apps.Add(a);
                }

                r.Apps = apps;
                if (apps.Count == 0) r.AppsError = "no per-app energy rows found. File: " + csv;
            }
            catch (Exception ex)
            {
                r.AppsError = ex.Message;
            }
        }

        static string Describe(string raw, string name)
        {
            string l = name.ToLowerInvariant();
            if (l.StartsWith("emi_") || l == "unknown" || l == "(unknown)" || l == "system"
                || l == "svchost" || l == "dwm" || l == "csrss" || l == "services" || l == "lsass"
                || l == "wininit" || l == "registry" || l == "searchindexer")
                return "system";
            return "";
        }

        static string CleanName(string raw)
        {
            string n = (raw ?? "").Trim();
            if (n.Length == 0) return "(unknown)";
            int bang = n.IndexOf('!');
            if (bang > 0) n = n.Substring(0, bang);
            if (n.IndexOf('\\') >= 0 || n.IndexOf('/') >= 0)
            {
                try { n = Path.GetFileNameWithoutExtension(n); } catch { }
            }
            int us = n.IndexOf('_');
            if (us > 0 && n.IndexOf('.') > 0 && n.IndexOf('.') < us) n = n.Substring(0, us);
            return n.Length == 0 ? "(unknown)" : n;
        }

        static List<string> SplitCsv(string line)
        {
            List<string> f = new List<string>();
            StringBuilder sb = new StringBuilder();
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                        else quoted = false;
                    }
                    else sb.Append(c);
                }
                else if (c == '"') quoted = true;
                else if (c == ',') { f.Add(sb.ToString()); sb.Clear(); }
                else sb.Append(c);
            }
            f.Add(sb.ToString());
            return f;
        }
    }
}