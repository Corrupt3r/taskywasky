using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace taskywasky
{
    // The pop-up message at the top right (the "Toast" box in MainWindow.xaml):
    //   fades in (0.4 s)  ->  the blue bar fills left to right at a constant speed (4 s)  ->  fades out (0.4 s).
    // The X closes it early (it fades out right away). A new message while one is showing replaces it and starts over.
    public sealed partial class MainWindow
    {
        const double ToastFadeSeconds = 0.4;
        const double ToastShowSeconds = 4.0;

        Storyboard toastIn, toastBar, toastOut;
        int toastId;     // changes with every new message, so a finished animation of an older message is ignored

        static Storyboard ToastAnim(DependencyObject target, string property, double to, double seconds, bool ease)
        {
            DoubleAnimation da = new DoubleAnimation();
            da.To = to;
            da.Duration = new Duration(TimeSpan.FromSeconds(seconds));
            if (ease) da.EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut };
            Storyboard sb = new Storyboard();
            Storyboard.SetTarget(da, target);
            Storyboard.SetTargetProperty(da, property);
            sb.Children.Add(da);
            return sb;
        }

        void StopToastAnimations()
        {
            if (toastIn != null) { toastIn.Stop(); toastIn = null; }
            if (toastBar != null) { toastBar.Stop(); toastBar = null; }
            if (toastOut != null) { toastOut.Stop(); toastOut = null; }
        }

        void ShowToast(string text)
        {
            StopToastAnimations();
            int id = ++toastId;
            ScaleTransform bar = (ScaleTransform)ToastBar.RenderTransform;
            bar.ScaleX = 0;
            Toast.Opacity = 0;
            ToastText.Text = text;
            Toast.Visibility = Visibility.Visible;

            toastIn = ToastAnim(Toast, "Opacity", 1.0, ToastFadeSeconds, true);
            toastIn.Completed += (s, e) =>
            {
                if (id != toastId) return;
                toastBar = ToastAnim(bar, "ScaleX", 1.0, ToastShowSeconds, false);   // constant speed
                toastBar.Completed += (s2, e2) =>
                {
                    if (id != toastId) return;
                    FadeOutToast(id);                                                   // immediately when it reaches the right side
                };
                toastBar.Begin();
            };
            toastIn.Begin();
        }

        void FadeOutToast(int id)
        {
            toastOut = ToastAnim(Toast, "Opacity", 0.0, ToastFadeSeconds, true);
            toastOut.Completed += (s, e) =>
            {
                if (id != toastId) return;
                StopToastAnimations();
                Toast.Opacity = 0;
                Toast.Visibility = Visibility.Collapsed;
            };
            toastOut.Begin();
        }

        void ToastClose_Click(object sender, RoutedEventArgs e)
        {
            if (Toast.Visibility != Visibility.Visible || toastOut != null) return;   // not showing, or already fading out
            double now = Toast.Opacity;
            if (toastIn != null) { toastIn.Stop(); toastIn = null; }
            if (toastBar != null) { toastBar.Stop(); toastBar = null; }
            Toast.Opacity = now;                                                       // keep where the fade-in had got to
            FadeOutToast(toastId);
        }
    }
}