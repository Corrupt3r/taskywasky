using System;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Markup;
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

            PollProcsCard.Visibility = sub == "procs" ? Visibility.Visible : Visibility.Collapsed;
            PollPerfCard.Visibility = sub == "perf" ? Visibility.Visible : Visibility.Collapsed;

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
            if (shown) ShowPerfRows();   // a page may have changed its own rate since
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

        // ---------------- Performance pages: universal rate, or one box per page ----------------

        const int FanMinMs = 100;          // the universal rate and the Fan box never go faster than this
        bool universalOn;
        int universalMs = 100;

        // The rate a page really reads at.
        int EffectiveMs(int page)
        {
            if (universalOn) return page == PageFan ? Math.Max(FanMinMs, universalMs) : universalMs;
            return page == PageCpu ? cpuPollMs : page == PageMem ? memPollMs : page == PageDisk ? diskPollMs
                 : page == PageWifi ? wifiPollMs : page == PageGpu ? gpuPollMs : page == PageFan ? fanPollMs : tempPollMs;
        }

        static void SetTimer(DispatcherTimer t, int ms)
        {
            TimeSpan span = TimeSpan.FromMilliseconds(ms);
            if (t.Interval == span) return;
            bool running = t.IsEnabled;
            t.Stop();                      // the old timing is dropped completely
            t.Interval = span;
            if (running) t.Start();
        }

        void ApplyRates()
        {
            SetTimer(cpuTimer, EffectiveMs(PageCpu));
            SetTimer(memTimer, EffectiveMs(PageMem));
            SetTimer(diskTimer, EffectiveMs(PageDisk));
            SetTimer(wifiTimer, EffectiveMs(PageWifi));
            SetTimer(gpuTimer, EffectiveMs(PageGpu));
            SetTimer(fanTimer, EffectiveMs(PageFan));
            SetTimer(sensorTimer, EffectiveMs(PageTemps));
            rateShownFor = -1;             // the page's rate row is redrawn next time
        }

        // shows the saved settings (called once at launch)
        void ShowPerfRates()
        {
            UniversalSlider.Value = (1000 - universalMs) / 50.0;
            UniversalText.Text = universalMs + " ms";
            MoveThumb(UniversalToggle, universalOn, false);
            ShowUniversalState();
            ShowPerfRows();
            // Universal starts open only while it is on, Per page only while it is off
            uniOpen = universalOn;
            UniWrap.Visibility = uniOpen ? Visibility.Visible : Visibility.Collapsed;
            UniWrap.Height = uniOpen ? double.NaN : 0;
            perfOpen = !universalOn;
            PerfWrap.Visibility = perfOpen ? Visibility.Visible : Visibility.Collapsed;
            PerfWrap.Height = perfOpen ? double.NaN : 0;
            PerfChevronTurn.Angle = perfOpen ? 180 : 0;
        }

        void ShowUniversalState()
        {
            UniversalSlider.IsEnabled = universalOn;
            UniversalBlock.Opacity = universalOn ? 1.0 : 0.4;
            // Per page stays where it is; while the universal rate is on, all but its title is grayed out
            PerfRows.Opacity = universalOn ? 0.4 : 1.0;   // the title and arrow keep their color
            PerfRows.IsHitTestVisible = !universalOn;
        }

        RateRow rowCpu, rowMem, rowDisk, rowWifi, rowGpu, rowTemps, rowFan;

        // Puts the rate each page really reads at on its control (the controls are made the first time).
        void ShowPerfRows()
        {
            if (rowCpu == null)
            {
                rowCpu = NewRow(HostCpu, Presets(PageCpu), 50, ms => cpuPollMs = ms);
                rowMem = NewRow(HostMem, Presets(PageMem), 50, ms => memPollMs = ms);
                rowDisk = NewRow(HostDisk, Presets(PageDisk), 50, ms => diskPollMs = ms);
                rowWifi = NewRow(HostWifi, Presets(PageWifi), 50, ms => wifiPollMs = ms);
                rowGpu = NewRow(HostGpu, Presets(PageGpu), 50, ms => gpuPollMs = ms);
                rowTemps = NewRow(HostTemps, Presets(PageTemps), 50, ms => tempPollMs = ms);
                rowFan = NewRow(HostFan, Presets(PageFan), FanMinMs, ms => fanPollMs = ms);
            }
            rowCpu.Show(EffectiveMs(PageCpu), false);
            rowMem.Show(EffectiveMs(PageMem), false);
            rowDisk.Show(EffectiveMs(PageDisk), false);
            rowWifi.Show(EffectiveMs(PageWifi), false);
            rowGpu.Show(EffectiveMs(PageGpu), false);
            rowTemps.Show(EffectiveMs(PageTemps), false);
            rowFan.Show(EffectiveMs(PageFan), false);
        }

        RateRow NewRow(Border host, int[] presets, int minMs, Action<int> save)
        {
            RateRow row = null;
            row = new RateRow(presets, minMs, ms =>
            {
                save(ms);
                ApplyRates();
                SaveRates();
                row.Show(ms, true);
            });
            host.Child = row.Root;
            return row;
        }

        void UniversalToggle_Tapped(object sender, TappedRoutedEventArgs e)
        {
            bool want = e.GetPosition(UniversalToggle).X >= UniversalToggle.ActualWidth / 2;
            e.Handled = true;
            if (want == universalOn) return;
            universalOn = want;
            MoveThumb(UniversalToggle, want, true);
            ShowUniversalState();
            ShowPerfRows();

            SlideUniversal(want);               // closes when turned off, opens when turned on
            SlidePerPage(!want);                // Per page closes while the universal rate is on

            ApplyRates();
            SaveRates();
        }

        void UniversalSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
        {
            if (!uiReady) return;
            universalMs = 1000 - (int)Math.Round(e.NewValue) * 50;
            UniversalText.Text = universalMs + " ms";
            ShowPerfRows();
            ApplyRates();
            SaveRates();
        }

        // ---------------- the two boxes that open and close (they slide like the Grouping ones) ----------------

        bool uniOpen, perfOpen = true;
        Storyboard uniAnim, perfAnim;

        void Wrap_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            ((FrameworkElement)sender).Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        }

        void UniversalHeader_Tapped(object sender, TappedRoutedEventArgs e) { SlideUniversal(!uniOpen); }

        void PerfChevron_Click(object sender, RoutedEventArgs e) { SlidePerPage(!perfOpen); }

        void PerfHeader_Tapped(object sender, TappedRoutedEventArgs e) { SlidePerPage(!perfOpen); }

        // the arrow already handles its own click, so the header behind it must not toggle a second time
        void PerfChevron_Tapped(object sender, TappedRoutedEventArgs e) { e.Handled = true; }

        void SlideUniversal(bool open)
        {
            if (open == uniOpen) return;
            uniOpen = open;
            uniAnim?.Stop();
            uniAnim = Slide(UniWrap, UniversalBlock, null, open);
        }

        void SlidePerPage(bool open)
        {
            if (open == perfOpen) return;
            perfOpen = open;
            double angleFrom = PerfChevronTurn.Angle;   // read before a running animation is stopped
            perfAnim?.Stop();
            PerfChevronTurn.Angle = angleFrom;
            perfAnim = Slide(PerfWrap, PerfRows, PerfChevronTurn, open);
        }

        Storyboard Slide(Grid wrap, FrameworkElement content, RotateTransform arrow, bool open)
        {
            double fromH = wrap.Visibility == Visibility.Visible ? wrap.ActualHeight : 0;
            double toH = 0;
            if (open)
            {
                double width = PollPerfCard.ActualWidth > 0 ? PollPerfCard.ActualWidth : double.PositiveInfinity;
                content.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                toH = content.DesiredSize.Height;
            }
            wrap.Height = fromH;
            wrap.Visibility = Visibility.Visible;

            Storyboard sb = new Storyboard();
            DoubleAnimation ha = (DoubleAnimation)TabAnim(wrap, "Height", fromH, toH, 220);
            ha.EnableDependentAnimation = true;      // Height is a layout property
            sb.Children.Add(ha);
            if (arrow != null) sb.Children.Add(TabAnim(arrow, "Angle", arrow.Angle, open ? 180 : 0, 220));
            sb.Completed += (s, a) =>
            {
                sb.Stop();
                if (arrow != null) arrow.Angle = open ? 180 : 0;
                if (open) wrap.Height = double.NaN;
                else { wrap.Height = 0; wrap.Visibility = Visibility.Collapsed; }
            };
            sb.Begin();
            return sb;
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
                    if (p[0] == "universal") { universalOn = ms == 1; continue; }
                    ms = Math.Max(50, Math.Min(1000, ms));
                    if (p[0] == "gpu") gpuPollMs = ms;
                    else if (p[0] == "fan") fanPollMs = Math.Max(FanMinMs, ms);
                    else if (p[0] == "temps") tempPollMs = ms;
                    else if (p[0] == "procs") procPollMs = ms;
                    else if (p[0] == "cpu") cpuPollMs = ms;
                    else if (p[0] == "mem") memPollMs = ms;
                    else if (p[0] == "disk") diskPollMs = ms;
                    else if (p[0] == "wifi") wifiPollMs = ms;
                    else if (p[0] == "universalms") universalMs = ms;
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
                System.IO.File.WriteAllLines(RatesPath(), new[] { "gpu=" + gpuPollMs, "fan=" + fanPollMs, "temps=" + tempPollMs, "procs=" + procPollMs,
                    "cpu=" + cpuPollMs, "mem=" + memPollMs, "disk=" + diskPollMs, "wifi=" + wifiPollMs,
                    "universal=" + (universalOn ? 1 : 0), "universalms=" + universalMs });
            }
            catch { }
        }
    }

    // A copy of the pages' polling rate control: Slow | Normal | Fast | Realtime | dropdown with a slider.
    sealed class RateRow
    {
        const string Markup = @"
<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' Height='32' CornerRadius='8' BorderThickness='1'
        Background='{ThemeResource ControlFillColorDefaultBrush}' BorderBrush='{ThemeResource ControlStrokeColorDefaultBrush}'>
  <Grid>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='76' /><ColumnDefinition Width='76' /><ColumnDefinition Width='76' /><ColumnDefinition Width='76' /><ColumnDefinition Width='32' />
    </Grid.ColumnDefinitions>
    <Border Grid.ColumnSpan='4' Width='72' Height='26' Margin='2,0,0,0' HorizontalAlignment='Left' VerticalAlignment='Center'
            CornerRadius='6' Background='{ThemeResource ControlFillColorSecondaryBrush}' IsHitTestVisible='False'>
      <Border.RenderTransform><TranslateTransform /></Border.RenderTransform>
      <Border Width='3' Height='14' CornerRadius='1.5' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='3,0,0,0'
              Background='{ThemeResource AccentFillColorDefaultBrush}' />
    </Border>
    <Rectangle Grid.ColumnSpan='5' Width='1' Height='16' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='76,0,0,0'
               IsHitTestVisible='False' Fill='{ThemeResource DividerStrokeColorDefaultBrush}' />
    <Rectangle Grid.ColumnSpan='5' Width='1' Height='16' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='152,0,0,0'
               IsHitTestVisible='False' Fill='{ThemeResource DividerStrokeColorDefaultBrush}' />
    <Rectangle Grid.ColumnSpan='5' Width='1' Height='16' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='228,0,0,0'
               IsHitTestVisible='False' Fill='{ThemeResource DividerStrokeColorDefaultBrush}' />
    <Rectangle Grid.ColumnSpan='5' Width='1' Height='16' HorizontalAlignment='Left' VerticalAlignment='Center' Margin='304,0,0,0'
               IsHitTestVisible='False' Fill='{ThemeResource DividerStrokeColorDefaultBrush}' />
    <Border Grid.Column='0' Background='Transparent'><TextBlock Text='Slow' HorizontalAlignment='Center' VerticalAlignment='Center' /></Border>
    <Border Grid.Column='1' Background='Transparent'><TextBlock Text='Normal' HorizontalAlignment='Center' VerticalAlignment='Center' /></Border>
    <Border Grid.Column='2' Background='Transparent'><TextBlock Text='Fast' HorizontalAlignment='Center' VerticalAlignment='Center' /></Border>
    <Border Grid.Column='3' Background='Transparent'><TextBlock Text='Realtime' HorizontalAlignment='Center' VerticalAlignment='Center' /></Border>
    <Border Grid.Column='4' Background='Transparent'>
      <FontIcon Glyph='&#xE70D;' FontSize='8' HorizontalAlignment='Center' VerticalAlignment='Center' RenderTransformOrigin='0.5,0.5'>
        <FontIcon.RenderTransform><RotateTransform /></FontIcon.RenderTransform>
      </FontIcon>
      <FlyoutBase.AttachedFlyout>
        <Flyout Placement='BottomEdgeAlignedRight'>
          <Flyout.FlyoutPresenterStyle>
            <Style TargetType='FlyoutPresenter'>
              <Setter Property='CornerRadius' Value='12' />
              <Setter Property='Padding' Value='16,12,16,12' />
              <Setter Property='Background' Value='#272727' />
            </Style>
          </Flyout.FlyoutPresenterStyle>
          <StackPanel Width='260' Spacing='6'>
            <Grid>
              <TextBlock Text='Polling interval' FontWeight='SemiBold' />
              <TextBlock HorizontalAlignment='Right' Opacity='0.7' />
            </Grid>
            <Slider Minimum='0' Maximum='19' StepFrequency='1' TickPlacement='None' />
            <Grid>
              <TextBlock Text='1000 ms (lightest)' FontSize='12' Opacity='0.7' />
              <TextBlock FontSize='12' Opacity='0.7' HorizontalAlignment='Right' />
            </Grid>
          </StackPanel>
        </Flyout>
      </FlyoutBase.AttachedFlyout>
    </Border>
  </Grid>
</Border>";

        public readonly Border Root;
        readonly Border thumb;
        readonly UIElement[] lines;
        readonly TextBlock value;
        readonly Slider slider;
        bool setting;                  // true while the slider is moved by code

        readonly int[] presets;        // Slow, Normal, Fast, Realtime

        public RateRow(int[] presets, int minMs, Action<int> picked)
        {
            this.presets = presets;
            Root = (Border)XamlReader.Load(Markup);
            Grid grid = (Grid)Root.Child;
            thumb = (Border)grid.Children[0];
            lines = new[] { grid.Children[1], grid.Children[2], grid.Children[3], grid.Children[4] };

            for (int i = 0; i < 4; i++)
            {
                int ms = presets[i];
                UIElement button = grid.Children[5 + i];
                if (ms < minMs) { button.Opacity = 0.4; button.IsHitTestVisible = false; continue; }   // Fan stops at 100 ms
                button.Tapped += (a, b) => picked(ms);
            }

            Border more = (Border)grid.Children[9];
            RotateTransform turn = (RotateTransform)((FontIcon)more.Child).RenderTransform;
            Flyout flyout = (Flyout)FlyoutBase.GetAttachedFlyout(more);
            StackPanel panel = (StackPanel)flyout.Content;
            value = (TextBlock)((Grid)panel.Children[0]).Children[1];
            slider = (Slider)panel.Children[1];
            slider.Maximum = (1000 - minMs) / 50;
            ((TextBlock)((Grid)panel.Children[2]).Children[1]).Text = minMs + " ms (fastest)";

            more.Tapped += (a, b) => FlyoutBase.ShowAttachedFlyout(more);
            flyout.Opening += (a, b) => Turn(turn, 180);
            flyout.Closing += (a, b) => Turn(turn, 0);
            slider.ValueChanged += (a, e) =>
            {
                if (!setting) picked(1000 - (int)Math.Round(e.NewValue) * 50);
            };
        }

        static void Turn(RotateTransform arrow, double angle)
        {
            Animate(arrow, "Angle", angle, 220);
        }

        static void Animate(DependencyObject target, string property, double to, int ms)
        {
            DoubleAnimation da = new DoubleAnimation();
            da.To = to;
            da.Duration = new Duration(TimeSpan.FromMilliseconds(ms));
            da.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            Storyboard.SetTarget(da, target);
            Storyboard.SetTargetProperty(da, property);
            Storyboard sb = new Storyboard();
            sb.Children.Add(da);
            sb.Begin();
        }

        public void Show(int ms, bool animate)
        {
            int idx = Array.IndexOf(presets, ms);
            lines[0].Opacity = (idx == 0 || idx == 1) ? 0.0 : 1.0;   // no divider where the selection sits
            lines[1].Opacity = (idx == 1 || idx == 2) ? 0.0 : 1.0;
            lines[2].Opacity = (idx == 2 || idx == 3) ? 0.0 : 1.0;
            lines[3].Opacity = idx == 3 ? 0.0 : 1.0;
            thumb.Opacity = idx >= 0 ? 1.0 : 0.0;
            if (idx >= 0)
            {
                TranslateTransform shift = (TranslateTransform)thumb.RenderTransform;
                // Always moved by an animation (instant when not animating): an earlier animation keeps
                // holding X, so setting X directly would leave the highlight on the old button.
                Animate(shift, "X", idx * 76.0, animate ? 200 : 0);
            }
            value.Text = ms + " ms";
            setting = true;
            slider.Value = (1000 - ms) / 50.0;
            setting = false;
        }
    }
}