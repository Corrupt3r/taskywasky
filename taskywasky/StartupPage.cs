using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media;

namespace taskywasky
{
    // One visible row of the Startup apps list.
    public sealed class StartRow : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public StartEntry Entry;
        public bool Busy;
        public string Name { get; set; } = "";
        public string Publisher { get; set; } = "";
        public string IconKey { get; set; } = "";
        public string Command { get; set; } = "";

        string impact = "", lastImpact = "Not measured";
        public string Impact { get { return impact; } }
        public bool AdminBlocked;                              // rows that can't run as administrator (Store apps, services)
        // The Run as admin switch is grayed out for those rows, and while the row's startup switch is Off
        public double AdminOpacity { get { return AdminBlocked || Entry == null || !Entry.Enabled ? 0.35 : 1.0; } }
        // Windhawk is controlled inside its own app: its switch is grayed out and explains why on hover
        public double ToggleOpacity { get { return Entry != null && Entry.ServiceName.Length > 0 ? 0.4 : 1.0; } }
        public string ToggleTip { get { return Entry != null && Entry.ServiceName.Length > 0 ? "Must be changed in the Windhawk app" : Command; } }
        public bool CanRemove { get { return Entry != null && !Entry.Enabled; } }   // a row can only be removed while it is Off

        ImageSource icon;
        public ImageSource Icon { get { return icon; } }
        public Visibility IconVis { get { return icon == null ? Visibility.Collapsed : Visibility.Visible; } }
        public Visibility GenericVis { get { return icon == null ? Visibility.Visible : Visibility.Collapsed; } }

        // Remembers the new on/off state and keeps the startup impact in step (switching back on restores it).
        public void SetState(bool on, string impactIfOn)
        {
            if (impactIfOn != null && impactIfOn != "None") lastImpact = impactIfOn;
            impact = on ? lastImpact : "None";
            if (Entry != null) Entry.Enabled = on;
            Raise("Impact"); Raise("CanRemove"); Raise("AdminOpacity");
        }

        public void SetIcon(ImageSource ic)
        {
            if (object.ReferenceEquals(icon, ic)) return;
            icon = ic;
            Raise("Icon"); Raise("IconVis"); Raise("GenericVis");
        }

        void Raise(string p)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(p));
        }
    }

    // Startup apps tab. Reads only while the tab is open.
    public sealed partial class MainWindow
    {
        readonly ObservableCollection<StartRow> startRows = new ObservableCollection<StartRow>();
        bool startBound, startActive, startLoading, startIconHooked;

        void SetStartupActive(bool on)
        {
            startActive = on;
            if (on)
            {
                if (!startBound) { StartList.ItemsSource = startRows; startBound = true; }
                if (!startIconHooked) { IconReady += OnStartIconReady; startIconHooked = true; }
                LoadStartup();
            }
            else
            {
                if (startIconTimer != null) startIconTimer.Stop();
                startRows.Clear();      // nothing is kept while the tab is hidden
            }
        }

        async void LoadStartup()
        {
            if (startLoading) return;
            startLoading = true;
            StartStatus.Text = "Loading...";
            List<StartEntry> list = null;
            try { list = await System.Threading.Tasks.Task.Run(() => StartupInfo.Read()); }
            catch { }
            startLoading = false;

            if (!startActive || list == null) { StartStatus.Text = ""; return; }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            startRows.Clear();
            foreach (StartEntry e in list)
            {
                StartRow r = new StartRow();
                r.Entry = e;
                r.Name = e.Name;
                r.Publisher = e.Publisher;
                r.Command = e.Command;
                r.AdminBlocked = e.StoreFamily.Length > 0 || e.ServiceName.Length > 0;
                r.SetState(e.Enabled, e.Impact);
                r.IconKey = e.Pkg.Length > 0 ? "pkg:" + e.Pkg : e.Path;

                startRows.Add(r);
            }

            // Icons are requested only after every row is in the list: an icon already saved on disk finishes at once,
            // and its row has to exist by then or it never receives the icon.
            foreach (StartRow r in startRows)
            {
                if (r.IconKey.Length == 0) continue;
                Microsoft.UI.Xaml.Media.ImageSource ic;
                if (iconCache.TryGetValue(r.IconKey, out ic)) { if (ic != null) r.SetIcon(ic); continue; }
                if (!iconAsked.Contains(r.IconKey)) LoadIcon(r.IconKey, r.Entry.Path, r.Entry.Pkg);
            }
            StartIconRetry();
            StartStatus.Text = startRows.Count + " startup apps";
        }

        // An icon that failed to load is asked for again every 5 seconds (at most 6 times) while the tab is open.
        DispatcherTimer startIconTimer;
        int startIconTicks;

        void StartIconRetry()
        {
            startIconTicks = 0;
            if (startIconTimer == null)
            {
                startIconTimer = new DispatcherTimer();
                startIconTimer.Interval = TimeSpan.FromSeconds(5);
                startIconTimer.Tick += StartIconTick;
            }
            startIconTimer.Start();
        }

        void StartIconTick(object sender, object e)
        {
            startIconTicks++;
            bool missing = false;
            foreach (StartRow r in startRows)
            {
                if (r.IconKey.Length == 0 || r.Icon != null) continue;
                Microsoft.UI.Xaml.Media.ImageSource ic;
                if (iconCache.TryGetValue(r.IconKey, out ic)) { if (ic != null) r.SetIcon(ic); continue; }   // null = gave up
                missing = true;
                if (!iconAsked.Contains(r.IconKey)) LoadIcon(r.IconKey, r.Entry.Path, r.Entry.Pkg);
            }
            if (!missing || startIconTicks >= 6 || !startActive) startIconTimer.Stop();
        }

        // An icon finished loading (shared with the Processes tab): hand it to any row waiting for it.
        void OnStartIconReady(string key)
        {
            Microsoft.UI.Xaml.Media.ImageSource ic;
            if (!iconCache.TryGetValue(key, out ic) || ic == null) return;
            foreach (StartRow r in startRows)
                if (string.Equals(r.IconKey, key, StringComparison.OrdinalIgnoreCase)) r.SetIcon(ic);
        }

        // The highlight slides between Off and On (same motion as the polling-rate control).
        const double ThumbTravel = 50.0;

        static Border ThumbOf(Border toggle)
        {
            Grid g = toggle == null ? null : toggle.Child as Grid;
            return g != null && g.Children.Count > 0 ? g.Children[0] as Border : null;
        }

        static void MoveThumb(Border toggle, bool on, bool animate)
        {
            Border thumb = ThumbOf(toggle);
            TranslateTransform t = thumb == null ? null : thumb.RenderTransform as TranslateTransform;
            if (t == null) return;
            double to = on ? ThumbTravel : 0.0, from = t.X;
            if (from == to) return;
            t.X = to;
            if (!animate) return;
            DoubleAnimation da = new DoubleAnimation();
            da.From = from;
            da.To = to;
            da.Duration = new Duration(TimeSpan.FromMilliseconds(200));
            da.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            da.FillBehavior = FillBehavior.Stop;   // afterwards the value set above stays
            Storyboard sb = new Storyboard();
            Storyboard.SetTarget(da, t);
            Storyboard.SetTargetProperty(da, "X");
            sb.Children.Add(da);
            sb.Begin();
        }

        // A row was bound to the switch: put the highlight where it belongs (no animation).
        void Thumb_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
        {
            StartRow r = args.NewValue as StartRow;
            Border thumb = sender as Border;
            if (r == null || r.Entry == null || thumb == null) return;
            TranslateTransform t = thumb.RenderTransform as TranslateTransform;
            if (t == null) return;
            bool on = (thumb.Tag as string) == "admin" ? r.Entry.AdminOn : r.Entry.Enabled;
            t.X = on ? ThumbTravel : 0.0;
        }

        // Click on the Off | On switch: the half you click is the state you get.
        async void StartToggle_Tapped(object sender, TappedRoutedEventArgs e)
        {
            Border tg = sender as Border;
            StartRow r = tg == null ? null : tg.DataContext as StartRow;
            if (r == null || r.Entry == null || r.Busy) return;

            bool want = e.GetPosition(tg).X >= tg.ActualWidth / 2;
            StartEntry en = r.Entry;
            if (en.ServiceName.Length > 0) { StartStatus.Text = "\"" + r.Name + "\" must be changed in the Windhawk app"; return; }
            if (want == en.Enabled) return;
            if (en.Locked) { StartStatus.Text = "\"" + r.Name + "\" is controlled by policy and can't be changed here"; return; }

            r.Busy = true;
            MoveThumb(tg, want, true);
            string err = await System.Threading.Tasks.Task.Run(() => StartupInfo.SetEnabled(en, want));
            bool? now = await System.Threading.Tasks.Task.Run(() => StartupInfo.Check(en));
            r.Busy = false;

            if (err.Length > 0) StartStatus.Text = "Couldn't change \"" + r.Name + "\": " + err;
            else if (now.HasValue && now.Value != want) StartStatus.Text = "Windows did not keep the change for \"" + r.Name + "\"";
            else StartStatus.Text = startRows.Count + " startup apps";

            bool shown = now.HasValue ? now.Value : (err.Length == 0 ? want : en.Enabled);
            r.SetState(shown, null);
            MoveThumb(tg, shown, true);   // back to the real state if the change didn't happen
        }

        // Click on the "Run as admin" switch: starts the app elevated at sign-in, without the UAC prompt.
        async void StartAdmin_Tapped(object sender, TappedRoutedEventArgs e)
        {
            Border tg = sender as Border;
            StartRow r = tg == null ? null : tg.DataContext as StartRow;
            if (r == null || r.Entry == null || r.Busy) return;
            StartEntry en = r.Entry;
            if (en.StoreFamily.Length > 0) { StartStatus.Text = "Store apps can't be started as administrator from here"; return; }
            if (en.ServiceName.Length > 0) { StartStatus.Text = "\"" + r.Name + "\" is a service and must be changed in the Windhawk app"; return; }
            if (!en.Enabled) { StartStatus.Text = "Turn \"" + r.Name + "\" On first: Run as admin only matters while it starts with Windows"; return; }

            bool want = e.GetPosition(tg).X >= tg.ActualWidth / 2;
            if (want == en.AdminOn) return;
            if (en.Locked) { StartStatus.Text = "\"" + r.Name + "\" is controlled by policy and can't be changed here"; return; }

            r.Busy = true;
            MoveThumb(tg, want, true);
            string err = await System.Threading.Tasks.Task.Run(() => StartupInfo.SetAdmin(en, want));
            bool actual = await System.Threading.Tasks.Task.Run(() => StartupInfo.CheckAdmin(en));
            r.Busy = false;

            en.AdminOn = actual;
            if (err.Length > 0) StartStatus.Text = "Couldn't change \"" + r.Name + "\": " + err;
            else StartStatus.Text = startRows.Count + " startup apps";
            MoveThumb(tg, actual, true);
        }

        // Removes the row from this list (only allowed while it is Off). Nothing is changed in Windows.
        async void StartRemove_Click(object sender, RoutedEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            StartRow r = fe == null ? null : fe.DataContext as StartRow;
            if (r == null || r.Entry == null || r.Busy) return;
            StartEntry en = r.Entry;
            if (en.Enabled) { StartStatus.Text = "Turn \"" + r.Name + "\" Off first, then it can be removed from the list"; return; }

            ContentDialog dlg = new ContentDialog();
            dlg.XamlRoot = this.Content.XamlRoot;
            dlg.Title = "Remove \"" + r.Name + "\" from this list?";
            dlg.Content = "It stays Off in Windows. This only hides the row here; nothing is deleted.\n\n"
                        + "To get it back, you can re-add it with the \"Add app\" button and choose its program again, "
                        + "or delete its line in %LOCALAPPDATA%\\taskywasky\\hidden-startup.txt and press Refresh.";
            dlg.PrimaryButtonText = "Remove";
            dlg.CloseButtonText = "Cancel";
            dlg.DefaultButton = ContentDialogButton.Close;
            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            string err = StartupInfo.Hide(en);
            if (err.Length > 0) { StartStatus.Text = "Couldn't remove \"" + r.Name + "\": " + err; return; }
            startRows.Remove(r);
            StartStatus.Text = startRows.Count + " startup apps";
        }

        // Opens the normal Windows "Open" window, and makes the chosen program or AutoHotkey script start with Windows.
        async void StartAdd_Click(object sender, RoutedEventArgs e)
        {
            string file = PickExe();
            if (string.IsNullOrEmpty(file)) return;

            // the same program or script can only be in the list once
            StartEntry dup = null;
            try { dup = await System.Threading.Tasks.Task.Run(() => StartupInfo.FindDuplicate(file)); } catch { }
            if (dup != null)
            {
                if (StartupInfo.IsHiddenRow(dup))
                {
                    StartupInfo.Restore(dup);
                    LoadStartup();
                    ShowToast("\"" + dup.Name + "\" was removed from the list. It is back now.");
                }
                else ShowToast("\"" + dup.Name + "\" is already in the startup list.");
                return;
            }

            string err = StartupInfo.AddExe(file);
            if (err.Length > 0) { StartStatus.Text = "Couldn't add it: " + err; return; }
            LoadStartup();
        }

        // The classic Open window (works while the app runs as administrator, which the newer picker doesn't).
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OpenFileNameW
        {
            public int lStructSize;
            public IntPtr hwndOwner, hInstance, lpstrFilter, lpstrCustomFilter;
            public int nMaxCustFilter, nFilterIndex;
            public IntPtr lpstrFile;
            public int nMaxFile;
            public IntPtr lpstrFileTitle;
            public int nMaxFileTitle;
            public IntPtr lpstrInitialDir, lpstrTitle;
            public int Flags;
            public short nFileOffset, nFileExtension;
            public IntPtr lpstrDefExt, lCustData, lpfnHook, lpTemplateName, pvReserved;
            public int dwReserved, FlagsEx;
        }

        [DllImport("comdlg32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetOpenFileNameW")]
        static extern bool GetOpenFileName(ref OpenFileNameW ofn);

        string PickExe(string titleText = null, string filterText = null)
        {
            const int Chars = 1040;
            IntPtr file = Marshal.AllocHGlobal(Chars * 2);
            IntPtr filter = Marshal.StringToHGlobalUni(filterText ?? "Programs and AutoHotkey scripts (*.exe;*.ahk)\0*.exe;*.ahk\0All files (*.*)\0*.*\0");
            IntPtr title = Marshal.StringToHGlobalUni(titleText ?? "Choose a program or AutoHotkey script to start with Windows");
            try
            {
                Marshal.WriteInt16(file, 0, 0);
                OpenFileNameW o = new OpenFileNameW();
                o.lStructSize = Marshal.SizeOf(typeof(OpenFileNameW));
                o.hwndOwner = WinRT.Interop.WindowNative.GetWindowHandle(this);
                o.lpstrFilter = filter;
                o.nFilterIndex = 1;
                o.lpstrFile = file;
                o.nMaxFile = Chars;
                o.lpstrTitle = title;
                o.Flags = 0x1000 | 0x800 | 0x80000 | 0x8;   // file must exist, path must exist, Explorer style, keep working folder
                if (!GetOpenFileName(ref o)) return null;
                return Marshal.PtrToStringUni(file);
            }
            finally
            {
                Marshal.FreeHGlobal(file);
                Marshal.FreeHGlobal(filter);
                Marshal.FreeHGlobal(title);
            }
        }

        void StartRefresh_Click(object sender, RoutedEventArgs e)
        {
            LoadStartup();
        }
    }
}