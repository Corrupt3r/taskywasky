using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace taskywasky
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private Window? _window;

        // One copy at a time: a second launch just brings the open window to the front and exits.
        static Mutex? instanceMutex;
        static EventWaitHandle? showEvent;

        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App()
        {
            // The "show" signal is created first by every copy, so a second copy can never miss it.
            showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\taskywasky-show");
            bool first;
            instanceMutex = new Mutex(true, @"Local\taskywasky-single-instance", out first);
            if (!first)
            {
                try
                {
                    AllowSetForegroundWindow(-1);   // lets the open copy take focus
                    showEvent.Set();
                }
                catch { }
                Environment.Exit(0);
            }

            InitializeComponent();
        }

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            _window = new MainWindow();
            _window.Activate();

            Thread listener = new Thread(() =>
            {
                while (showEvent != null && showEvent.WaitOne())
                {
                    Window? w = _window;
                    if (w != null) w.DispatcherQueue.TryEnqueue(() => BringToFront(w));
                }
            });
            listener.IsBackground = true;
            listener.Start();
        }

        static void BringToFront(Window w)
        {
            try
            {
                IntPtr h = WinRT.Interop.WindowNative.GetWindowHandle(w);
                if (IsIconic(h)) ShowWindow(h, 9);   // SW_RESTORE
                SetForegroundWindow(h);
            }
            catch { }
        }
    }
}