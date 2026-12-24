using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace taskywasky
{
    // The search box in the title bar. It filters the Processes tab by app name, program name or process id.
    public sealed partial class MainWindow
    {
        string procQuery = "";                                                   // what is typed in the search box (empty = show everything)
        readonly HashSet<string> procForced = new HashSet<string>();             // rows opened because something inside them matches

        void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            procQuery = (SearchBox.Text ?? "").Trim();
            RenderProcesses();
        }

        // ---- filtering ----
        bool MatchesSearch(ProcGroup g, string q)
        {
            if (g.Key.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (ProcInfo.Item it in g.Items)
            {
                if (it.Pid.ToString().IndexOf(q, StringComparison.Ordinal) >= 0) return true;
                if (it.Exe != null && it.Exe.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        // A row that matches is shown as usual (its insides only if you opened it).
        // A row that doesn't match is shown only if something inside it does, and then it is opened and shows just those.
        void EmitFiltered(ProcGroup g, int level, List<ProcGroup> order, List<int> levels, string q)
        {
            if (MatchesSearch(g, q)) { EmitRow(g, level, order, levels); return; }
            if (!Expandable(g)) return;

            List<ProcGroup> kids = g.IsBundle ? new List<ProcGroup>(g.Children) : BuildProcs(g);
            SortGroups(kids);
            List<ProcGroup> inner = new List<ProcGroup>();
            List<int> innerLevels = new List<int>();
            foreach (ProcGroup k in kids) EmitFiltered(k, level + 1, inner, innerLevels, q);
            if (inner.Count == 0) return;

            procForced.Add(g.FullKey);
            order.Add(g); levels.Add(level);
            order.AddRange(inner); levels.AddRange(innerLevels);
        }

        // ---- clicks inside the title bar ----
        // The title bar is a drag area. The search box has to be told to take the clicks itself.
        void SearchRegion_Changed(object sender, object e)
        {
            try
            {
                if (SearchHost.XamlRoot == null || SearchHost.ActualWidth <= 0) return;
                double scale = SearchHost.XamlRoot.RasterizationScale;
                Windows.Foundation.Point p = SearchHost.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, 0));
                Windows.Graphics.RectInt32 r = new Windows.Graphics.RectInt32(
                    (int)Math.Round(p.X * scale), (int)Math.Round(p.Y * scale),
                    (int)Math.Round(SearchHost.ActualWidth * scale), (int)Math.Round(SearchHost.ActualHeight * scale));
                Microsoft.UI.Input.InputNonClientPointerSource src = Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
                src.SetRegionRects(Microsoft.UI.Input.NonClientRegionKind.Passthrough, new Windows.Graphics.RectInt32[] { r });
            }
            catch { }
        }
    }
}