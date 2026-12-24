using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace taskywasky
{
    // Your own groups and the programs you moved into groups.
    // Saved in %LOCALAPPDATA%\taskywasky\groups.txt, one line each:
    //   g|Group name             a group you made
    //   p|program.exe|Group      a program placed in a group (an empty group name = taken out of its built-in group)
    //   d|Built-in group         a built-in group you deleted (disbanded)
    static class GroupStore
    {
        public static readonly string[] BuiltIn = { "System", "Windows 11", "Windows services", "Windows security", "Vendors and Drivers" };
        static readonly List<string> custom = new List<string>();
        static readonly Dictionary<string, string> put = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly List<string> disbanded = new List<string>();                                                    // built-in groups you deleted
        static bool loaded;
        static readonly List<string> procGroups = new List<string>();                                                   // rows you made on the Processes sub-tab
        static readonly Dictionary<string, string> merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // program.exe -> the row it sits inside

        static string FilePath()
        {
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky", "groups.txt");
        }

        public static void Load()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                string f = FilePath();
                if (!File.Exists(f)) return;
                foreach (string line in File.ReadAllLines(f))
                {
                    string[] p = line.Split('|');
                    if (p[0] == "g" && p.Length >= 2 && p[1].Length > 0 && !Exists(p[1])) custom.Add(p[1]);
                    else if (p[0] == "p" && p.Length >= 3 && p[1].Length > 0) put[p[1]] = p[2];
                    else if (p[0] == "d" && p.Length >= 2 && IsBuiltIn(p[1]) && !IsDisbanded(p[1])) disbanded.Add(p[1]);
                    else if (p[0] == "n" && p.Length >= 2 && p[1].Length > 0 && !IsProcGroup(p[1])) procGroups.Add(p[1]);
                    else if (p[0] == "m" && p.Length >= 3 && p[1].Length > 0 && p[2].Length > 0) merged[p[1]] = p[2];
                }
                // a program pointing at a group that no longer exists goes back to normal
                List<string> dead = new List<string>();
                foreach (KeyValuePair<string, string> kv in put) if (kv.Value.Length > 0 && !Exists(kv.Value)) dead.Add(kv.Key);
                foreach (string k in dead) put.Remove(k);
            }
            catch { }
        }

        public static void Save()
        {
            try
            {
                string f = FilePath();
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(f));
                StringBuilder sb = new StringBuilder();
                foreach (string c in custom) sb.Append("g|").Append(c).Append('\n');
                foreach (KeyValuePair<string, string> kv in put) sb.Append("p|").Append(kv.Key).Append('|').Append(kv.Value).Append('\n');
                foreach (string d in disbanded) sb.Append("d|").Append(d).Append('\n');
                foreach (string n in procGroups) sb.Append("n|").Append(n).Append('\n');
                foreach (KeyValuePair<string, string> kv in merged) sb.Append("m|").Append(kv.Key).Append('|').Append(kv.Value).Append('\n');
                File.WriteAllText(f, sb.ToString());
            }
            catch { }
        }

        public static bool IsBuiltIn(string name)
        {
            foreach (string b in BuiltIn) if (string.Equals(b, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static bool Exists(string name)
        {
            if (IsBuiltIn(name)) return true;
            foreach (string c in custom) if (string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static List<string> All()
        {
            Load();
            List<string> l = new List<string>();
            foreach (string b in BuiltIn) if (!IsDisbanded(b)) l.Add(b);
            l.AddRange(custom);
            return l;
        }

        public static string Clean(string name)
        {
            StringBuilder sb = new StringBuilder();
            foreach (char ch in (name ?? "").Trim()) if (ch != '|' && !char.IsControl(ch)) sb.Append(ch);
            string s = sb.ToString().Trim();
            return s.Length > 40 ? s.Substring(0, 40).Trim() : s;
        }

        // "" when the name is fine, otherwise the reason it isn't
        public static string CheckName(string name)
        {
            Load();
            string s = Clean(name);
            if (s.Length == 0) return "Type a name for the group.";
            if (Exists(s)) return "A group called \"" + s + "\" already exists.";
            return "";
        }

        public static bool AddGroup(string name)
        {
            Load();
            if (Exists(name)) return false;
            custom.Add(name);
            return true;
        }

        public static bool IsDisbanded(string name)
        {
            foreach (string d in disbanded) if (string.Equals(d, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static bool AnyDisbanded() { Load(); return disbanded.Count > 0; }

        // Disband a built-in group: it disappears and its programs go back to being normal rows.
        public static void Disband(string name)
        {
            Load();
            if (!IsBuiltIn(name) || IsDisbanded(name)) return;
            List<string> gone = ExesIn(name);
            foreach (string exe in gone) put.Remove(exe);
            disbanded.Add(name);
        }

        public static void RestoreAll() { Load(); disbanded.Clear(); }

        public static void RemoveGroup(string name)
        {
            Load();
            custom.RemoveAll(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            List<string> gone = ExesIn(name);
            foreach (string exe in gone) put.Remove(exe);
        }

        // null = no choice made (Windows' own rules decide); "" = taken out of its group; otherwise the group name
        public static string OverrideOf(string exe)
        {
            Load();
            string g;
            return put.TryGetValue(exe, out g) ? g : null;
        }

        public static void Put(string exe, string group) { Load(); put[exe] = group; }
        public static void Clear(string exe) { Load(); put.Remove(exe); }

        // ---- process rows (Settings > Grouping > Processes): a program placed inside another row of the Processes tab ----
        public static bool HasMerges() { Load(); return merged.Count > 0; }

        // null = the program keeps its own row; otherwise the name of the row it sits inside
        public static string MergeOf(string exe)
        {
            Load();
            string g;
            return merged.TryGetValue(exe, out g) ? g : null;
        }

        public static void Merge(string exe, string row) { Load(); merged[exe] = row; }
        public static void Unmerge(string exe) { Load(); merged.Remove(exe); }

        public static List<string> ExesMergedInto(string row)
        {
            Load();
            List<string> l = new List<string>();
            foreach (KeyValuePair<string, string> kv in merged) if (string.Equals(kv.Value, row, StringComparison.OrdinalIgnoreCase)) l.Add(kv.Key);
            return l;
        }

        public static bool IsProcGroup(string name)
        {
            foreach (string c in procGroups) if (string.Equals(c, name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static List<string> ProcGroupNames() { Load(); return new List<string>(procGroups); }

        public static string CheckProcName(string name)
        {
            Load();
            string s = Clean(name);
            if (s.Length == 0) return "Type a name for the group.";
            if (IsProcGroup(s)) return "A group called \"" + s + "\" already exists.";
            return "";
        }

        public static void AddProcGroup(string name) { Load(); if (!IsProcGroup(name)) procGroups.Add(name); }

        public static void RemoveProcGroup(string name)
        {
            Load();
            procGroups.RemoveAll(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            foreach (string exe in ExesMergedInto(name)) merged.Remove(exe);
        }

        public static List<string> ExesIn(string group)
        {
            Load();
            List<string> l = new List<string>();
            foreach (KeyValuePair<string, string> kv in put) if (string.Equals(kv.Value, group, StringComparison.OrdinalIgnoreCase)) l.Add(kv.Key);
            return l;
        }
    }

    // Settings > Grouping tab, the tab switch animation, and the "..." menu of the Processes tab.
    public sealed partial class MainWindow
    {
        sealed class SnapProc
        {
            public string Row = "";   // the Processes-tab row it sits in by itself ("" = a Windows part)
            public string Exe = "", Name = "", Rule = "";   // Rule = the group Windows' own rules give it ("" = none)
            public string Path = "", Pkg = "";     // for the app icon
            public int Count;
            public List<KeyValuePair<uint, string>> Procs = new List<KeyValuePair<uint, string>>();     // every process behind it: pid + the name the Processes tab shows
        }

        List<SnapProc> grpSnap;                                                    // programs running right now (only kept while Settings is open)
        readonly HashSet<string> grpExpanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool grpLoading;
        string settingsTab = "grouping";
        Storyboard settingsSb;
        string grpSub = "groups";          // the pill under the Grouping heading: "groups" or "procs"
        Storyboard pillSb;

        static SolidColorBrush GrpBrush(byte a, byte r, byte g, byte b)
        {
            return new SolidColorBrush(Windows.UI.Color.FromArgb(a, r, g, b));
        }

        // ---------------- tabs ----------------

        void SettingsTab_Tapped(object sender, TappedRoutedEventArgs e)
        {
            string tab = ((FrameworkElement)sender).Tag as string;
            if (tab == null || tab == settingsTab) return;
            ShowSettingsTab(tab);
        }

        static Timeline TabAnim(DependencyObject target, string prop, double from, double to, int ms)
        {
            DoubleAnimation a = new DoubleAnimation();
            a.From = from;
            a.To = to;
            a.Duration = new Duration(TimeSpan.FromMilliseconds(ms));
            CubicEase ease = new CubicEase();
            ease.EasingMode = EasingMode.EaseOut;
            a.EasingFunction = ease;
            Storyboard.SetTarget(a, target);
            Storyboard.SetTargetProperty(a, prop);
            return a;
        }

        // The new page fades in and slides up a little, the tab's underline grows while the old one shrinks.
        void ShowSettingsTab(string tab)
        {
            bool toGroup = tab == "grouping";
            ScrollViewer inc = toGroup ? GroupingScroll : CustomScroll;
            ScrollViewer outg = toGroup ? CustomScroll : GroupingScroll;
            TranslateTransform shift = toGroup ? GroupingShift : CustomShift;
            ScaleTransform lineIn = toGroup ? GroupLineScale : CustomLineScale;
            ScaleTransform lineOut = toGroup ? CustomLineScale : GroupLineScale;
            TextBlock txtIn = toGroup ? TabGroupText : TabCustomText;
            TextBlock txtOut = toGroup ? TabCustomText : TabGroupText;

            if (settingsSb != null) settingsSb.Stop();
            settingsTab = tab;

            outg.Visibility = Visibility.Collapsed;
            inc.Visibility = Visibility.Visible;
            inc.Opacity = 0;
            shift.Y = 18;
            lineIn.ScaleX = 0;
            lineOut.ScaleX = 1;
            txtIn.Opacity = 1;
            txtOut.Opacity = 0.6;

            Storyboard sb = new Storyboard();
            sb.Children.Add(TabAnim(inc, "Opacity", 0, 1, 220));
            sb.Children.Add(TabAnim(shift, "Y", 18, 0, 260));
            sb.Children.Add(TabAnim(lineIn, "ScaleX", 0, 1, 220));
            sb.Children.Add(TabAnim(lineOut, "ScaleX", 1, 0, 160));
            sb.Completed += (s, a) =>
            {
                sb.Stop();
                inc.Opacity = 1;
                shift.Y = 0;
                lineIn.ScaleX = 1;
                lineOut.ScaleX = 0;
            };
            settingsSb = sb;
            sb.Begin();

            if (toGroup) LoadGroupSnapshot();
        }

        // Called from Nav_SelectionChanged when Settings is opened or left.
        void SettingsPageShown(bool shown)
        {
            if (GroupList == null) return;
            if (shown)
            {
                GroupStore.Load();
                if (settingsTab == "grouping") LoadGroupSnapshot();
            }
            else
            {
                grpSnap = null;                  // nothing is kept while Settings is closed
                GroupList.Children.Clear();
            }
        }

        // ---------------- the Groups / Processes pill ----------------

        void GroupSub_Tapped(object sender, TappedRoutedEventArgs e)
        {
            string sub = ((FrameworkElement)sender).Tag as string;
            if (sub == null || sub == grpSub) return;
            ShowGroupSub(sub);
        }

        void ShowGroupSub(string sub)
        {
            bool toProcs = sub == "procs";
            double from = PillShift.X;
            if (pillSb != null) pillSb.Stop();
            PillShift.X = from;
            grpSub = sub;

            GroupDesc.Text = toProcs
                ? "Every row of the Processes tab. Use + to put a running program inside a row, the arrow to see what is inside."
                : "Pick which programs the Processes tab keeps together in one row. Use + to add programs, the arrow to see what is inside.";

            double to = toProcs ? 92 : 0;
            Storyboard sb = new Storyboard();
            sb.Children.Add(TabAnim(PillShift, "X", from, to, 200));
            sb.Children.Add(TabAnim(GroupList, "Opacity", 0, 1, 180));
            sb.Completed += (s, a) =>
            {
                sb.Stop();
                PillShift.X = to;
                GroupList.Opacity = 1;
            };
            pillSb = sb;
            BuildGroupRows();
            sb.Begin();
        }

        // ---------------- running programs ----------------

        async void LoadGroupSnapshot()
        {
            if (grpLoading) return;
            grpLoading = true;
            try
            {
                grpSnap = await System.Threading.Tasks.Task.Run(() => TakeSnapshot());
            }
            catch { }
            finally { grpLoading = false; }
            if (SettingsView.Visibility == Visibility.Visible) BuildGroupRows();
        }

        // Looks at every running program, and works out which row of the Processes tab it sits in (the same way that tab does it).
        static List<SnapProc> TakeSnapshot()
        {
            List<ProcInfo.Item> items = ProcInfo.Read();
            Dictionary<uint, ProcInfo.Item> byPid = new Dictionary<uint, ProcInfo.Item>(items.Count);
            foreach (ProcInfo.Item it in items) byPid[it.Pid] = it;

            Dictionary<string, SnapProc> d = new Dictionary<string, SnapProc>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ProcGroup> leaves = new Dictionary<string, ProcGroup>(StringComparer.OrdinalIgnoreCase);
            Dictionary<uint, string> owner = new Dictionary<uint, string>();     // pid -> exe of the program it counts for
            foreach (ProcInfo.Item it in items)
            {
                ProcInfo.Item eff = it;
                if (IsChainProc(it))      // WebView2 helpers follow the app that owns them
                {
                    ProcInfo.Item host = HostOf(it, byPid);
                    if (host == null) continue;
                    eff = host;
                }
                if (string.IsNullOrEmpty(eff.Exe)) continue;

                SnapProc s;
                if (!d.TryGetValue(eff.Exe, out s))
                {
                    s = new SnapProc();
                    s.Exe = eff.Exe;
                    s.Name = string.IsNullOrEmpty(eff.App) ? eff.Exe : eff.App;
                    s.Rule = BundleOf(eff.Exe, eff.Path ?? "", eff.App ?? "", eff.Pkg ?? "");
                    d[eff.Exe] = s;
                }
                s.Count++;
                s.Procs.Add(new KeyValuePair<uint, string>(it.Pid, ProcLabel(it)));
                if (s.Path.Length == 0 && !string.IsNullOrEmpty(eff.Path)) s.Path = eff.Path;
                if (s.Pkg.Length == 0 && !string.IsNullOrEmpty(eff.Pkg)) s.Pkg = eff.Pkg;
                owner[it.Pid] = eff.Exe;

                string full = (s.Rule.Length > 0 ? s.Rule + "/" : "") + s.Name;
                ProcGroup g;
                if (!leaves.TryGetValue(full, out g))
                {
                    g = new ProcGroup();
                    g.Key = s.Name; g.FullKey = full; g.Bundle = s.Rule;
                    leaves[full] = g;
                }
                g.Count++;
                g.Items.Add(it);
                g.Mem += it.MemBytes;
                if (g.Path.Length == 0 && !string.IsNullOrEmpty(eff.Path)) g.Path = eff.Path;
            }

            MergeHelpers(leaves);      // background helpers (updaters, crash handlers...) go under the app they belong to

            foreach (ProcGroup g in leaves.Values)
            {
                if (g.Bundle.Length > 0) continue;
                foreach (ProcInfo.Item it in g.Items)
                {
                    string ex;
                    SnapProc sp;
                    if (owner.TryGetValue(it.Pid, out ex) && d.TryGetValue(ex, out sp)) sp.Row = g.Key;
                }
            }
            ProcInfo.Release();

            List<SnapProc> list = new List<SnapProc>(d.Values);
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        // The group a program is in right now: your choice if you made one, otherwise Windows' own rule.
        string GroupOfSnap(SnapProc s)
        {
            string ov = GroupStore.OverrideOf(s.Exe);
            return ov != null ? ov : s.Rule;
        }

        static string GroupGlyph(string name)
        {
            if (name == BundleWin11) return "";
            return BundleGlyph(name);
        }

        // ---------------- the Grouping page ----------------

        static Button GrpIconButton(string glyph, string tip)
        {
            Button b = new Button();
            b.Content = new FontIcon { Glyph = glyph, FontSize = 14 };
            b.Padding = new Thickness(10, 6, 10, 6);
            b.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            b.BorderThickness = new Thickness(0);
            b.VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetToolTip(b, tip);
            return b;
        }

        void BuildGroupRows()
        {
            GroupStore.Load();
            GroupRestoreBtn.Visibility = (grpSub != "procs" && GroupStore.AnyDisbanded()) ? Visibility.Visible : Visibility.Collapsed;
            if (grpSub == "procs") { BuildProcRows(); return; }
            GroupList.Children.Clear();
            GroupStatus.Text = grpSnap == null ? "Looking at the programs that are running..." : "";
            foreach (string name in GroupStore.All()) GroupList.Children.Add(MakeGroupCard(name));
        }

        // One card of the Grouping page: icon, name, + (add programs), arrow (slides the list open and shut) and a trash can.
        // A tap anywhere on the card does the same as the arrow.
        Border BuildCard(string expKey, string name, string glyph, string sub, Flyout picker, List<UIElement> rows, string emptyText, Action onDelete, FrameworkElement iconOverride = null, bool tightRows = false)
        {
            Grid head = new Grid();
            head.ColumnSpacing = 8;
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FontIcon icon = new FontIcon { Glyph = glyph, FontSize = 18, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            FrameworkElement iconEl = iconOverride != null ? iconOverride : icon;
            Grid.SetColumn(iconEl, 0);
            head.Children.Add(iconEl);

            StackPanel titles = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            titles.Children.Add(new TextBlock { Text = sub, FontSize = 12, Opacity = 0.7 });
            Grid.SetColumn(titles, 1);
            head.Children.Add(titles);

            Button plus = GrpIconButton("", "Add programs to this group");
            plus.Flyout = picker;
            Grid.SetColumn(plus, 2);
            head.Children.Add(plus);

            bool open = grpExpanded.Contains(expKey);
            Button chev = GrpIconButton("\uE70D", "Show the programs in this group");     // always the down arrow (ChevronDown); it is rotated, not swapped
            RotateTransform chevRot = new RotateTransform { Angle = open ? 180 : 0 };
            FontIcon chevIcon = (FontIcon)chev.Content;
            chevIcon.RenderTransform = chevRot;
            chevIcon.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
            Grid.SetColumn(chev, 3);
            head.Children.Add(chev);

            if (onDelete != null)
            {
                Button trash = GrpIconButton("", "Delete this group");
                trash.Click += (s, e) => onDelete();
                Grid.SetColumn(trash, 4);
                head.Children.Add(trash);
            }

            // tightRows: the rows touch each other top to bottom (no gap), so the row hover never drops out between two rows
            StackPanel list = new StackPanel { Spacing = tightRows ? 0 : 2, Margin = new Thickness(30, 10, 0, 0) };
            if (rows.Count == 0 && emptyText != null)
                list.Children.Add(new TextBlock { Text = emptyText, FontSize = 12, Opacity = 0.6 });
            foreach (UIElement r in rows) list.Children.Add(r);

            // The list sits in a wrapper whose height slides open and shut; the wrapper clips what is outside it.
            Grid wrap = new Grid();
            wrap.Children.Add(list);
            wrap.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            wrap.Height = open ? double.NaN : 0;
            wrap.SizeChanged += (s, e) =>
            {
                wrap.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            };

            Storyboard anim = null;
            Action toggle = () =>
            {
                bool opening = !grpExpanded.Contains(expKey);
                if (opening) grpExpanded.Add(expKey); else grpExpanded.Remove(expKey);

                // start from wherever a running animation has got to
                double fromH = wrap.Visibility == Visibility.Visible ? wrap.ActualHeight : 0;
                double angleFrom = chevRot.Angle;
                if (anim != null) anim.Stop();

                double toH = 0;
                if (opening)
                {
                    list.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                    toH = list.DesiredSize.Height;
                }
                wrap.Height = fromH;
                chevRot.Angle = angleFrom;
                wrap.Visibility = Visibility.Visible;

                Storyboard sb = new Storyboard();
                DoubleAnimation ha = (DoubleAnimation)TabAnim(wrap, "Height", fromH, toH, 220);
                ha.EnableDependentAnimation = true;      // Height is a layout property
                sb.Children.Add(ha);
                sb.Children.Add(TabAnim(chevRot, "Angle", angleFrom, opening ? 180 : 0, 220));
                sb.Completed += (s2, a2) =>
                {
                    sb.Stop();
                    chevRot.Angle = opening ? 180 : 0;
                    if (opening) wrap.Height = double.NaN;
                    else { wrap.Height = 0; wrap.Visibility = Visibility.Collapsed; }
                };
                anim = sb;
                sb.Begin();
            };

            chev.Click += (s, e) => toggle();

            StackPanel body = new StackPanel();
            body.Children.Add(head);
            body.Children.Add(wrap);

            Border card = new Border();
            card.Background = GrpBrush(0x0F, 0xFF, 0xFF, 0xFF);
            card.BorderBrush = GrpBrush(0x12, 0xFF, 0xFF, 0xFF);
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(8);
            card.Padding = new Thickness(16, 10, 10, 10);
            card.Child = body;
            // only the header opens and closes the list; a click inside the opened list does nothing
            head.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            head.Tapped += (s, e) =>
            {
                DependencyObject d = e.OriginalSource as DependencyObject;
                while (d != null && d != head)
                {
                    if (d is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase) return;
                    d = VisualTreeHelper.GetParent(d);
                }
                if (d == head) toggle();
            };
            return card;
        }

        Border MakeGroupCard(string name)
        {
            bool builtIn = GroupStore.IsBuiltIn(name);
            List<SnapProc> members = new List<SnapProc>();
            List<string> idle = new List<string>();     // placed here by you but not running right now
            if (grpSnap != null)
            {
                HashSet<string> running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (SnapProc s in grpSnap)
                {
                    running.Add(s.Exe);
                    if (string.Equals(GroupOfSnap(s), name, StringComparison.OrdinalIgnoreCase)) members.Add(s);
                }
                foreach (string exe in GroupStore.ExesIn(name)) if (!running.Contains(exe)) idle.Add(exe);
            }
            int total = members.Count + idle.Count;

            List<UIElement> rows = new List<UIElement>();
            foreach (SnapProc s in members) rows.Add(MakeMemberRow(name, s.Name, s.Exe, s.Rule, false));
            foreach (string exe in idle) rows.Add(MakeMemberRow(name, exe, exe, "", true));

            string sub = (builtIn ? "Built in" : "Yours") + "  -  " + (grpSnap == null ? "loading..." : total + (total == 1 ? " program" : " programs"));
            string gname = name;
            Action del = () => GroupDelete(gname);       // built-in groups have a trash can too: it disbands them
            return BuildCard("g:" + name, name, GroupGlyph(name), sub, MakePicker(name), rows,
                             (grpSnap != null && total == 0) ? "No programs here yet. Use the + button to add some." : null, del, null, true);
        }

        // ---------------- the Processes sub-tab: the rows of the Processes tab that have programs inside ----------------

        // The row a program sits in: the one you put it in, otherwise the row it sits in by itself ("" = a Windows part).
        static string ProcKeyOf(SnapProc s)
        {
            string m = GroupStore.MergeOf(s.Exe);
            return m != null ? m : s.Row;
        }

        // row name -> the programs in it (Windows parts are left out: they live in the Groups tab)
        SortedDictionary<string, List<SnapProc>> ProcRowMap()
        {
            SortedDictionary<string, List<SnapProc>> map = new SortedDictionary<string, List<SnapProc>>(StringComparer.OrdinalIgnoreCase);
            if (grpSnap == null) return map;
            foreach (SnapProc s in grpSnap)
            {
                string k = ProcKeyOf(s);
                if (k.Length == 0) continue;
                if (GroupStore.MergeOf(s.Exe) == null && GroupOfSnap(s).Length > 0) continue;
                List<SnapProc> l;
                if (!map.TryGetValue(k, out l)) { l = new List<SnapProc>(); map[k] = l; }
                l.Add(s);
            }
            return map;
        }

        static int RowProcs(List<SnapProc> members)
        {
            int n = 0;
            foreach (SnapProc s in members) n += s.Count;
            return n;
        }

        // Shows every row that has sub-processes (like Discord (8)), plus the apps you added with Add group.
        void BuildProcRows()
        {
            GroupStore.Load();
            GroupList.Children.Clear();
            GroupStatus.Text = grpSnap == null ? "Looking at the programs that are running..." : "";
            if (grpSnap == null) return;

            SortedDictionary<string, List<SnapProc>> map = ProcRowMap();
            foreach (string pg in GroupStore.ProcGroupNames()) if (!map.ContainsKey(pg)) map[pg] = new List<SnapProc>();

            int shown = 0;
            foreach (KeyValuePair<string, List<SnapProc>> kv in map)
            {
                if (RowProcs(kv.Value) < 2 && !GroupStore.IsProcGroup(kv.Key)) continue;
                GroupList.Children.Add(MakeProcCard(kv.Key, kv.Value));
                shown++;
            }
            if (shown == 0) GroupStatus.Text = "No row has sub-processes right now. Use Add group to add an app.";
        }

        Border MakeProcCard(string key, List<SnapProc> members)
        {
            bool mine = GroupStore.IsProcGroup(key);
            HashSet<string> running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<UIElement> rows = new List<UIElement>();
            // every single process, named like the Processes tab names them
            List<KeyValuePair<string, KeyValuePair<uint, SnapProc>>> all = new List<KeyValuePair<string, KeyValuePair<uint, SnapProc>>>();
            foreach (SnapProc s in members)
            {
                running.Add(s.Exe);
                foreach (KeyValuePair<uint, string> p in s.Procs)
                    all.Add(new KeyValuePair<string, KeyValuePair<uint, SnapProc>>(p.Value, new KeyValuePair<uint, SnapProc>(p.Key, s)));
            }
            all.Sort((a, b) =>
            {
                int c = string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase);
                return c != 0 ? c : a.Value.Key.CompareTo(b.Value.Key);
            });
            foreach (KeyValuePair<string, KeyValuePair<uint, SnapProc>> e in all)
                rows.Add(MakeProcEntryRow(e.Key, e.Value.Value.Exe, e.Value.Key, GroupStore.MergeOf(e.Value.Value.Exe) != null));
            foreach (string exe in GroupStore.ExesMergedInto(key))
                if (!running.Contains(exe)) rows.Add(MakeProcMemberRow(exe, exe, 0, true, true));

            int total = RowProcs(members);
            string sub = total > 0 ? "Running  -  " + total + (total == 1 ? " process" : " processes") : "Not running";
            string k = key;
            Action del = mine ? (Action)(() => ProcGroupDelete(k)) : null;
            return BuildCard("p:" + key, key, "\uE71D", sub, MakePicker(key, true), rows, "No programs here yet. Use the + button to add some.", del, AppIconFor(key, members), true);
        }

        // The app's own icon (same icons and cache as the Processes tab); the generic glyph shows until it has loaded or if it has none.
        FrameworkElement AppIconFor(string key, List<SnapProc> members)
        {
            Grid box = new Grid { Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            FontIcon fb = new FontIcon { Glyph = "\uE71D", FontSize = 18, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(fb);

            SnapProc pick = null;
            foreach (SnapProc m in members)
            {
                if (m.Path.Length == 0 && m.Pkg.Length == 0) continue;
                if (string.Equals(m.Name, key, StringComparison.OrdinalIgnoreCase)) { pick = m; break; }
                if (pick == null || m.Count > pick.Count) pick = m;
            }
            if (pick == null) return box;

            string ikey = pick.Pkg.Length > 0 ? "pkg:" + pick.Pkg : pick.Path;
            Image img = new Image { Width = 22, Height = 22, Stretch = Stretch.Uniform };
            box.Children.Add(img);

            Microsoft.UI.Xaml.Media.ImageSource ic;
            if (iconCache.TryGetValue(ikey, out ic))
            {
                if (ic != null) { img.Source = ic; fb.Visibility = Visibility.Collapsed; }
                return box;
            }
            if (!iconAsked.Contains(ikey)) LoadIcon(ikey, pick.Path, pick.Pkg);
            Action<string> h = null;
            h = k =>
            {
                if (!string.Equals(k, ikey, StringComparison.OrdinalIgnoreCase)) return;
                IconReady -= h;
                Microsoft.UI.Xaml.Media.ImageSource r;
                if (iconCache.TryGetValue(ikey, out r) && r != null) { img.Source = r; fb.Visibility = Visibility.Collapsed; }
            };
            IconReady += h;
            return box;
        }

        // Soft highlight while the mouse is over a row (stays on across the whole row, children included).
        static void RowHover(Grid row)
        {
            Brush hoverBrush = null;
            try { hoverBrush = Application.Current.Resources["SubtleFillColorSecondaryBrush"] as Brush; } catch { }
            if (hoverBrush == null) hoverBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            Brush noBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            row.AddHandler(UIElement.PointerEnteredEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => row.Background = hoverBrush), true);
            row.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => row.Background = hoverBrush), true);
            row.AddHandler(UIElement.PointerExitedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => row.Background = noBrush), true);
            row.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => row.Background = noBrush), true);
        }

        // One process of the row: its name as the Processes tab shows it, the program it belongs to and its PID.
        // A program you put into this row has a button to take it out (that takes out all of its processes).
        Grid MakeProcEntryRow(string label, string exe, uint pid, bool movedHere)
        {
            Grid row = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(-8, 0, 0, 0),
                Padding = new Thickness(8, 5, 8, 5)
            };     // rows touch top to bottom; same text position and line pitch as before
            RowHover(row);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = label, FontSize = 13, Opacity = 0.85 });       // a little dimmer than the card title, brighter than the details
            left.Children.Add(new TextBlock { Text = exe, FontSize = 12, Opacity = 0.5 });
            left.Children.Add(new TextBlock { Text = "PID " + pid, FontSize = 12, Opacity = 0.5 });
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            if (movedHere)
            {
                Button rm = GrpIconButton("\uE711", "Take " + exe + " out of this row (all of its processes)");
                rm.Padding = new Thickness(8, 4, 8, 4);
                rm.Opacity = 0;       // only visible while the mouse is over this one row
                // handledEventsToo + PointerMoved so that nothing inside the row can swallow the hover
                row.AddHandler(UIElement.PointerEnteredEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 1), true);
                row.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 1), true);
                row.AddHandler(UIElement.PointerExitedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 0), true);
                row.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 0), true);
                rm.Click += (s, e) =>
                {
                    GroupStore.Unmerge(exe);
                    GroupStore.Save();
                    BuildGroupRows();
                };
                Grid.SetColumn(rm, 1);
                row.Children.Add(rm);
            }
            return row;
        }

        // movedHere = you put it into this row (it has a button to take it out); otherwise it is part of the row by itself.
        Grid MakeProcMemberRow(string title, string exe, int procs, bool movedHere, bool idle)
        {
            Grid row = new Grid { Padding = new Thickness(0, 5, 0, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = title, FontSize = 13, Opacity = idle ? 0.55 : 1.0 });
            if (!string.Equals(title, exe, StringComparison.OrdinalIgnoreCase))
                left.Children.Add(new TextBlock { Text = exe, FontSize = 12, Opacity = 0.5 });
            if (procs > 1) left.Children.Add(new TextBlock { Text = procs + " processes", FontSize = 12, Opacity = 0.5 });
            if (idle) left.Children.Add(new TextBlock { Text = "not running", FontSize = 12, Opacity = 0.5 });
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            if (movedHere)
            {
                Button rm = GrpIconButton("", "Take it out of this row");
                rm.Padding = new Thickness(8, 4, 8, 4);
                rm.Click += (s, e) =>
                {
                    GroupStore.Unmerge(exe);
                    GroupStore.Save();
                    BuildGroupRows();
                };
                Grid.SetColumn(rm, 1);
                row.Children.Add(rm);
            }
            return row;
        }

        // Add group on this sub-tab: pick a running app that is a single program (no sub-processes) and put it in the list.
        async void AddProcRow()
        {
            if (grpSnap == null) return;
            List<SnapProc> cands = new List<SnapProc>();
            foreach (KeyValuePair<string, List<SnapProc>> kv in ProcRowMap())
            {
                if (kv.Value.Count != 1 || kv.Value[0].Count != 1 || GroupStore.IsProcGroup(kv.Key)) continue;
                cands.Add(kv.Value[0]);
            }

            StackPanel sp = new StackPanel { Spacing = 8, Width = 360 };
            TextBox search = new TextBox { PlaceholderText = "Search programs" };
            ListView lv = new ListView { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 320 };
            TextBlock none = new TextBlock { Text = "Every running app without sub-processes is already in the list.", FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            sp.Children.Add(search);
            sp.Children.Add(lv);
            sp.Children.Add(none);

            ContentDialog dlg = new ContentDialog();
            dlg.XamlRoot = this.Content.XamlRoot;
            dlg.Title = "Add an app";
            dlg.Content = sp;
            dlg.PrimaryButtonText = "Add";
            dlg.CloseButtonText = "Cancel";
            dlg.DefaultButton = ContentDialogButton.Primary;
            dlg.IsPrimaryButtonEnabled = false;

            Action refill = () =>
            {
                lv.Items.Clear();
                string q = (search.Text ?? "").Trim();
                foreach (SnapProc c in cands)
                {
                    if (q.Length > 0 && c.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && c.Exe.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    ListViewItem li = new ListViewItem();
                    li.Content = string.Equals(c.Name, c.Exe, StringComparison.OrdinalIgnoreCase) ? c.Name : c.Name + "    " + c.Exe;
                    li.Tag = c.Name;
                    lv.Items.Add(li);
                }
                none.Visibility = lv.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            };
            search.TextChanged += (s, e) => refill();
            lv.SelectionChanged += (s, e) => dlg.IsPrimaryButtonEnabled = lv.SelectedItem != null;
            refill();

            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            ListViewItem sel = lv.SelectedItem as ListViewItem;
            string key = sel == null ? null : sel.Tag as string;
            if (key == null) return;
            GroupStore.AddProcGroup(key);
            GroupStore.Save();
            grpExpanded.Add("p:" + key);
            BuildGroupRows();
        }

        async void ProcGroupDelete(string name)
        {
            ContentDialog dlg = new ContentDialog();
            dlg.XamlRoot = this.Content.XamlRoot;
            dlg.Title = "Remove \"" + name + "\" from this list?";
            dlg.Content = "Programs you put inside it go back to their own rows. Nothing is closed or uninstalled.";
            dlg.PrimaryButtonText = "Remove";
            dlg.CloseButtonText = "Cancel";
            dlg.DefaultButton = ContentDialogButton.Close;
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            GroupStore.RemoveProcGroup(name);
            GroupStore.Save();
            grpExpanded.Remove("p:" + name);
            BuildGroupRows();
        }

        Grid MakeMemberRow(string group, string title, string exe, string rule, bool idle)
        {
            Grid row = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(6),
                Margin = new Thickness(-8, 0, 0, 0),
                Padding = new Thickness(8, 1, 8, 1)
            };     // rows touch top to bottom, same line pitch as before
            RowHover(row);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = title, FontSize = 13, Opacity = idle ? 0.55 : 0.85 });
            if (!string.Equals(title, exe, StringComparison.OrdinalIgnoreCase))
                left.Children.Add(new TextBlock { Text = exe, FontSize = 12, Opacity = 0.5 });
            if (idle) left.Children.Add(new TextBlock { Text = "not running", FontSize = 12, Opacity = 0.5 });
            Grid.SetColumn(left, 0);
            row.Children.Add(left);

            Button rm = GrpIconButton("", "Take it out of this group");
            rm.Padding = new Thickness(8, 4, 8, 4);
            rm.Opacity = 0;       // only visible while the mouse is over this one row
            row.AddHandler(UIElement.PointerEnteredEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 1), true);
            row.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 1), true);
            row.AddHandler(UIElement.PointerExitedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 0), true);
            row.AddHandler(UIElement.PointerCanceledEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((s, e) => rm.Opacity = 0), true);
            rm.Click += (s, e) =>
            {
                // pulled out of its built-in group: show it as a normal app. Moved here by you: send it back where it was.
                if (string.Equals(rule, group, StringComparison.OrdinalIgnoreCase)) GroupStore.Put(exe, "");
                else GroupStore.Clear(exe);
                GroupStore.Save();
                BuildGroupRows();
            };
            Grid.SetColumn(rm, 1);
            row.Children.Add(rm);
            return row;
        }

        // The "+" flyout: every running program with a search bar at the top; tick the ones to add.
        Flyout MakePicker(string group, bool proc = false)
        {
            Flyout fl = new Flyout();
            fl.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight;

            StackPanel root = new StackPanel { Width = 360, Spacing = 8 };
            TextBox search = new TextBox { PlaceholderText = "Search programs" };
            StackPanel items = new StackPanel();
            ScrollViewer sv = new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = items };
            Button add = new Button { Content = "Add selected", IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Stretch };
            root.Children.Add(search);
            root.Children.Add(sv);
            root.Children.Add(add);
            fl.Content = root;

            HashSet<string> picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action refill = () =>
            {
                items.Children.Clear();
                if (grpSnap == null) { items.Children.Add(new TextBlock { Text = "Still loading...", FontSize = 12, Opacity = 0.6, Margin = new Thickness(4) }); return; }
                string q = (search.Text ?? "").Trim();
                int shown = 0;
                foreach (SnapProc s in grpSnap)
                {
                    string cur;
                    if (proc)
                    {
                        string pk = ProcKeyOf(s);
                        if (string.Equals(pk, group, StringComparison.OrdinalIgnoreCase)) continue;     // already in this row
                        if (pk.Length == 0 || (s.Rule.Length > 0 && GroupStore.MergeOf(s.Exe) == null)) continue;     // Windows parts are handled in the Groups tab
                        cur = string.Equals(pk, s.Name, StringComparison.OrdinalIgnoreCase) ? "" : pk;
                    }
                    else
                    {
                        cur = GroupOfSnap(s);
                        if (string.Equals(cur, group, StringComparison.OrdinalIgnoreCase)) continue;     // already in this group
                    }
                    if (q.Length > 0 && s.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && s.Exe.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    string exe = s.Exe;
                    CheckBox cb = new CheckBox();
                    cb.MinWidth = 0;
                    cb.HorizontalAlignment = HorizontalAlignment.Stretch;
                    cb.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                    cb.IsChecked = picked.Contains(exe);

                    Grid g = new Grid();
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    StackPanel names = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                    names.Children.Add(new TextBlock { Text = s.Name, FontSize = 13 });
                    if (!string.Equals(s.Name, s.Exe, StringComparison.OrdinalIgnoreCase))
                        names.Children.Add(new TextBlock { Text = s.Exe, FontSize = 12, Opacity = 0.5 });
                    g.Children.Add(names);
                    if (cur.Length > 0)
                    {
                        TextBlock inG = new TextBlock { Text = cur, FontSize = 12, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
                        Grid.SetColumn(inG, 1);
                        g.Children.Add(inG);
                    }
                    cb.Content = g;
                    cb.Checked += (x, y) => { picked.Add(exe); add.Content = "Add selected (" + picked.Count + ")"; add.IsEnabled = true; };
                    cb.Unchecked += (x, y) =>
                    {
                        picked.Remove(exe);
                        add.Content = picked.Count == 0 ? "Add selected" : "Add selected (" + picked.Count + ")";
                        add.IsEnabled = picked.Count > 0;
                    };
                    items.Children.Add(cb);
                    shown++;
                }
                if (shown == 0) items.Children.Add(new TextBlock { Text = "Nothing found.", FontSize = 12, Opacity = 0.6, Margin = new Thickness(4) });
            };

            search.TextChanged += (s, e) => refill();
            fl.Opening += (s, e) =>
            {
                picked.Clear();
                search.Text = "";
                add.Content = "Add selected";
                add.IsEnabled = false;
                refill();
            };
            add.Click += (s, e) =>
            {
                foreach (string exe in picked)
                {
                    if (proc) GroupStore.Merge(exe, group);
                    else GroupStore.Put(exe, group);
                }
                GroupStore.Save();
                fl.Hide();
                BuildGroupRows();
            };
            return fl;
        }

        // ---------------- new group / delete group ----------------

        // Asks for a name, makes the group and returns its name (null if cancelled).
        async System.Threading.Tasks.Task<string> AskNewGroupName(bool proc = false)
        {
            StackPanel sp = new StackPanel { Spacing = 8, Width = 320 };
            TextBox tb = new TextBox { PlaceholderText = "Group name", MaxLength = 40 };
            TextBlock err = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = GrpBrush(255, 255, 153, 164) };
            sp.Children.Add(tb);
            sp.Children.Add(err);

            ContentDialog dlg = new ContentDialog();
            dlg.XamlRoot = this.Content.XamlRoot;
            dlg.Title = proc ? "New process group" : "New group";
            dlg.Content = sp;
            dlg.PrimaryButtonText = "Add";
            dlg.CloseButtonText = "Cancel";
            dlg.DefaultButton = ContentDialogButton.Primary;
            dlg.Opened += (s, a) => tb.Focus(FocusState.Programmatic);
            dlg.PrimaryButtonClick += (s, a) =>
            {
                string bad = proc ? GroupStore.CheckProcName(tb.Text) : GroupStore.CheckName(tb.Text);
                if (bad.Length > 0) { err.Text = bad; a.Cancel = true; }
            };
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return null;

            string name = GroupStore.Clean(tb.Text);
            if (proc) GroupStore.AddProcGroup(name); else GroupStore.AddGroup(name);
            GroupStore.Save();
            return name;
        }

        async void GroupAdd_Click(object sender, RoutedEventArgs e)
        {
            if (grpSub == "procs") { AddProcRow(); return; }
            string n = await AskNewGroupName();
            if (n == null) return;
            grpExpanded.Add("g:" + n);
            BuildGroupRows();
        }

        void GroupRestore_Click(object sender, RoutedEventArgs e)
        {
            GroupStore.RestoreAll();
            GroupStore.Save();
            BuildGroupRows();
        }

        void GroupRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadGroupSnapshot();
        }

        async void GroupDelete(string name)
        {
            ContentDialog dlg = new ContentDialog();
            dlg.XamlRoot = this.Content.XamlRoot;
            bool builtIn = GroupStore.IsBuiltIn(name);
            dlg.Title = "Are you sure you want to delete \"" + name + "\"?";
            dlg.Content = builtIn ? "The group is disbanded: its programs go back to being normal rows. Nothing is closed or uninstalled. You can bring it back with Restore groups."
                                  : "Its programs go back to being normal rows. Nothing is closed or uninstalled.";
            dlg.PrimaryButtonText = "Yes, delete";
            dlg.CloseButtonText = "Cancel";
            dlg.DefaultButton = ContentDialogButton.Close;
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            if (builtIn) GroupStore.Disband(name); else GroupStore.RemoveGroup(name);
            GroupStore.Save();
            grpExpanded.Remove("g:" + name);
            BuildGroupRows();
        }

        // ---------------- the "..." menu of the Processes tab ----------------

        // The programs behind the selected row (empty if nothing usable is selected).
        List<string> SelectedExes()
        {
            List<string> r = new List<string>();
            ProcGroup g = SelectedGroup();
            if (g == null || g.IsBundle) return r;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcInfo.Item it in g.Items)
            {
                if (string.IsNullOrEmpty(it.Exe) || IsChainProc(it)) continue;
                if (seen.Add(it.Exe)) r.Add(it.Exe);
            }
            return r;
        }

        void ProcMenu_Opening(object sender, object e)
        {
            ProcAddToGroupMenu.Items.Clear();
            List<string> exes = SelectedExes();
            ProcAddToGroupMenu.IsEnabled = exes.Count > 0;
            if (exes.Count == 0) return;

            foreach (string name in GroupStore.All())
            {
                string gname = name;
                MenuFlyoutItem mi = new MenuFlyoutItem();
                mi.Text = name;
                mi.Click += (s, a) => AddSelectedToGroup(gname);
                ProcAddToGroupMenu.Items.Add(mi);
            }
            ProcAddToGroupMenu.Items.Add(new MenuFlyoutSeparator());
            MenuFlyoutItem nw = new MenuFlyoutItem();
            nw.Text = "New group...";
            nw.Click += async (s, a) =>
            {
                string n = await AskNewGroupName();
                if (n != null) AddSelectedToGroup(n);
            };
            ProcAddToGroupMenu.Items.Add(nw);
        }

        void AddSelectedToGroup(string group)
        {
            List<string> exes = SelectedExes();
            if (exes.Count == 0) return;
            ProcGroup g = SelectedGroup();
            string label = g != null ? g.Key : exes[0];
            foreach (string x in exes) GroupStore.Put(x, group);
            GroupStore.Save();
            ShowToast("Added " + label + " to " + group);
            ProcTick();      // regroup right away
        }

        async void ProcNewGroup_Click(object sender, RoutedEventArgs e)
        {
            string n = await AskNewGroupName();
            if (n != null) ShowToast("Group \"" + n + "\" made. It shows up in the Processes tab once it has a program.");
        }

        void ProcManageGroups_Click(object sender, RoutedEventArgs e)
        {
            if (settingsTab != "grouping") ShowSettingsTab("grouping");
            Nav.SelectedItem = Nav.SettingsItem;
        }
    }
}