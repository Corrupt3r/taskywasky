using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;

namespace taskywasky
{
    // A scrolling graph that sits behind a tile's text.
    // New points are added every ~0.5 s (Push); the whole graph slides left every frame (Scroll)
    // so it moves continuously instead of stepping.
    // The left part fades out so the text on top stays readable.
    sealed class MiniGraph
    {
        const double FadeEnd = 0.35;   // fraction of the width where the fade-in finishes
        const byte FillAlphaRight = 70;
        const byte LineAlphaAtFadeEnd = 40;
        const byte LineAlphaRight = 255;

        public readonly Canvas Root = new Canvas();

        readonly Canvas inner = new Canvas();
        readonly Polygon fill = new Polygon();
        readonly Polyline line = new Polyline();
        readonly TranslateTransform move = new TranslateTransform();
        readonly double[] values;
        double w, h, dx;
        bool active = true;   // false while the Performance tab is hidden: values keep updating, drawing is skipped
        bool dirty;           // true if the picture is out of date with the values

        // Set to false when the graph is not on screen. Setting it back to true redraws it once, so it
        // looks exactly as if it had been drawn all along.
        public bool Active
        {
            get { return active; }
            set
            {
                if (active == value) return;
                active = value;
                if (active && dirty)
                {
                    double x = move.X;
                    Rebuild();
                    move.X = x;
                }
            }
        }

        public MiniGraph(Windows.UI.Color color, int pointCount)
        {
            values = new double[pointCount];

            line.Stroke = MakeFade(color, LineAlphaAtFadeEnd, LineAlphaRight);
            line.StrokeThickness = 1.5;
            fill.Fill = MakeFade(color, 0, FillAlphaRight);

            inner.RenderTransform = move;
            inner.Children.Add(fill);
            inner.Children.Add(line);
            Root.Children.Add(inner);
            Root.IsHitTestVisible = false;
            Root.SizeChanged += OnSizeChanged;
        }

        static GradientStop Stop(Windows.UI.Color c, byte alpha, double offset)
        {
            GradientStop s = new GradientStop();
            s.Color = Windows.UI.Color.FromArgb(alpha, c.R, c.G, c.B);
            s.Offset = offset;
            return s;
        }

        // Transparent at the left edge, aMid at FadeEnd, aRight at the right edge.
        static LinearGradientBrush MakeFade(Windows.UI.Color c, byte aMid, byte aRight)
        {
            LinearGradientBrush b = new LinearGradientBrush();
            b.StartPoint = new Point(0, 0);
            b.EndPoint = new Point(1, 0);
            b.GradientStops.Add(Stop(c, 0, 0.0));
            b.GradientStops.Add(Stop(c, aMid, FadeEnd));
            b.GradientStops.Add(Stop(c, aRight, 1.0));
            return b;
        }

        void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            w = e.NewSize.Width;
            h = e.NewSize.Height;
            RectangleGeometry clip = new RectangleGeometry();
            clip.Rect = new Rect(0, 0, w, h);
            Root.Clip = clip;
            Rebuild();
        }

        double Y(double percent)
        {
            if (percent < 0) percent = 0;
            if (percent > 100) percent = 100;
            return (h - 2) - percent / 100.0 * (h - 4);
        }

        // percent is 0..100
        public void Push(double percent)
        {
            PushQuiet(percent);
            Rebuild();
        }

        // Adds a value without redrawing (for loading many values at once; call Refresh afterwards).
        public void PushQuiet(double percent)
        {
            Array.Copy(values, 1, values, 0, values.Length - 1);
            values[values.Length - 1] = percent;
            dirty = true;
        }

        public void Refresh()
        {
            Rebuild();
        }

        // fraction 0..1 = how far we are between two Push calls
        public void Scroll(double fraction)
        {
            move.X = -fraction * dx;
        }

        void Rebuild()
        {
            if (!active) { dirty = true; return; }
            if (w <= 2 || h <= 2) return;
            dx = w / (values.Length - 1);

            PointCollection pts = new PointCollection();
            PointCollection fp = new PointCollection();
            fp.Add(new Point(0, h));
            for (int i = 0; i < values.Length; i++)
            {
                Point p = new Point(i * dx, Y(values[i]));
                pts.Add(p);
                fp.Add(p);
            }

            // One extra point past the right edge (holds the newest value) so the line
            // still reaches the edge while the graph is sliding left. The tiny y offset
            // keeps a perfectly flat line from having zero height (which would hide the gradient).
            Point ext = new Point(w + dx, Y(values[values.Length - 1]) - 0.01);
            pts.Add(ext);
            fp.Add(ext);
            fp.Add(new Point(w + dx, h));

            line.Points = pts;
            fill.Points = fp;
            move.X = 0;
            dirty = false;
        }
    }
}