using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace taskywasky
{
    // The Settings page: its tabs, the Polling tab and the saved polling rates.
    // Grouping.cs runs the Grouping tab and Customize.cs runs the Customizations tab.
    public sealed partial class MainWindow
    {
        string settingsTab = "grouping";
        Storyboard settingsSb;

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
            string[] names = { "grouping", "custom", "polling" };
            ScrollViewer[] pages = { GroupingScroll, CustomScroll, PollScroll };
            TranslateTransform[] shifts = { GroupingShift, CustomShift, PollShift };
            ScaleTransform[] lines = { GroupLineScale, CustomLineScale, PollLineScale };
            TextBlock[] texts = { TabGroupText, TabCustomText, TabPollText };
            int to = Array.IndexOf(names, tab), from = Array.IndexOf(names, settingsTab);
            if (to < 0) return;

            if (settingsSb != null) settingsSb.Stop();
            settingsTab = tab;

            for (int i = 0; i < pages.Length; i++)
            {
                pages[i].Visibility = i == to ? Visibility.Visible : Visibility.Collapsed;
                lines[i].ScaleX = i == from ? 1 : 0;
                texts[i].Opacity = i == to ? 1 : 0.6;
            }
            ScrollViewer inc = pages[to];
            TranslateTransform shift = shifts[to];
            ScaleTransform lineIn = lines[to], lineOut = lines[from];
            inc.Opacity = 0;
            shift.Y = 18;
            lineIn.ScaleX = 0;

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

            if (tab == "grouping") LoadGroupSnapshot();
        }

        // ---------------- Polling tab ----------------

        string pollSub = "procs";          // the pill on the Polling tab: "procs" or "perf"
        Storyboard pollPillSb;

        void PollSub_Tapped(object sender, TappedRoutedEventArgs e)
        {
            string sub = ((FrameworkElement)sender).Tag as string;
            if (sub == null || sub == pollSub) return;
            double from = PollPillShift.X;
            if (pollPillSb != null) pollPillSb.Stop();
            PollPillShift.X = from;
            pollSub = sub;

            // the Performance side has nothing on it yet
            PollProcsCard.Visibility = sub == "procs" ? Visibility.Visible : Visibility.Collapsed;

            double to = sub == "procs" ? 0 : 103;
            Storyboard sb = new Storyboard();
            sb.Children.Add(TabAnim(PollPillShift, "X", from, to, 200));
            sb.Completed += (s, a) =>
            {
                sb.Stop();
                PollPillShift.X = to;
            };
            pollPillSb = sb;
            sb.Begin();
        }

        void ProcRateSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!uiReady) return;
            SetProcRate(1000 - (int)Math.Round(e.NewValue) * 50);
        }

        // Called from Nav_SelectionChanged when Settings is opened or left.
        void SettingsPageShown(bool shown)
        {
            GroupingPageShown(shown);
        }

        // shows the saved Processes interval on the slider (called once at launch)
        void ShowProcRate()
        {
            ProcRateSlider.Value = (1000 - procPollMs) / 50.0;
            ProcRateText.Text = procPollMs + " ms";
            UpdateProcWarning(false);
        }

        bool procWarnShown;
        Storyboard procWarnSb;

        // Slides the warning out under the Processes slider below 600 ms, and back in at 600 ms or more.
        void UpdateProcWarning(bool animate)
        {
            bool show = procPollMs < 600;
            if (show == procWarnShown) return;
            procWarnShown = show;
            if (procWarnSb != null) procWarnSb.Stop();

            if (show)
            {
                ProcRateCard.CornerRadius = new CornerRadius(8, 8, 0, 0);   // square bottom, so the warning joins on
                ProcWarnClip.Visibility = Visibility.Visible;
            }
            if (!animate)
            {
                ProcWarnShift.Y = 0;
                return;
            }

            ProcWarnClip.UpdateLayout();
            double height = ProcWarnClip.ActualHeight;
            double from = show ? -height : 0, to = show ? 0 : -height;
            ProcWarnShift.Y = from;
            Storyboard sb = new Storyboard();
            sb.Children.Add(TabAnim(ProcWarnShift, "Y", from, to, 220));
            sb.Completed += (s, a) =>
            {
                sb.Stop();
                ProcWarnShift.Y = to;
                if (!procWarnShown)
                {
                    ProcWarnClip.Visibility = Visibility.Collapsed;
                    ProcRateCard.CornerRadius = new CornerRadius(8);
                }
            };
            procWarnSb = sb;
            sb.Begin();
        }

        void ProcWarnClip_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ProcWarnClip.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        }

        void SetProcRate(int ms)
        {
            procPollMs = Math.Max(50, Math.Min(1000, ms));
            if (procTimer != null) procTimer.Interval = TimeSpan.FromMilliseconds(procPollMs);
            ProcRateText.Text = procPollMs + " ms";
            UpdateProcWarning(true);
            SaveRates();
        }

        // ---------------- saved polling rates ----------------

        static string RatesPath()
        {
            return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "taskywasky", "rates.txt");
        }

        void LoadRates()
        {
            try
            {
                foreach (string line in System.IO.File.ReadAllLines(RatesPath()))
                {
                    string[] p = line.Split('=');
                    if (p.Length != 2 || !int.TryParse(p[1], out int ms)) continue;
                    ms = Math.Max(50, Math.Min(1000, ms));
                    if (p[0] == "gpu") gpuPollMs = ms;
                    else if (p[0] == "fan") fanPollMs = ms;
                    else if (p[0] == "temps") tempPollMs = ms;
                    else if (p[0] == "procs") procPollMs = ms;
                }
            }
            catch { }   // nothing saved yet: keep Fast
        }

        // Written on every change, so the choice survives however the app is closed.
        void SaveRates()
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(RatesPath()));
                System.IO.File.WriteAllLines(RatesPath(), new[] { "gpu=" + gpuPollMs, "fan=" + fanPollMs, "temps=" + tempPollMs, "procs=" + procPollMs });
            }
            catch { }
        }
    }
}