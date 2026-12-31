// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>
    /// Flux of a track: every interval between two pulses, placed by its position in the revolution and its length, with
    /// the histogram of the lengths on the right. A good track shows thin separate bands.
    /// </summary>
    public sealed class FluxView : Control
    {
        struct Mark
        {
            public double From, To; // ms
            public int Number, Lane;
            public TrackState State;
        }

        static readonly Color Light = Color.FromArgb(106, 171, 241), Dark = Color.FromArgb(14, 61, 126), Grid = Color.FromArgb(225, 224, 217);

        FluxStream stream;
        TrackAnalysis analysis;
        string title = "", message = "Select a track in the map.";
        int revolution;                 // 0 for all of them
        double from, to = 200;          // part shown, in ms
        double length = 200, top = 10;  // of a revolution in ms, and of the vertical axis in us
        float[] at = new float[0], us = new float[0];
        List<Mark> marks = new List<Mark>();
        int lanes = 1;                  // rows of the sectors: some protections write one inside another
        Bitmap cache;
        int[] bars = new int[0];
        Point mouse = new Point(-1, -1);
        int dragX; double dragFrom; bool dragging;

        public FluxView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = SystemColors.Window;
        }

        /// <summary>Complete revolutions of the track shown.</summary>
        public int Revolutions { get { return stream == null ? 0 : Math.Max(0, stream.IndexTime.Length - 1); } }
        public int Intervals { get { return at.Length; } }
        public int Sectors { get { return marks.Count; } }
        public string Title { get { return stream == null ? message : title; } }
        /// <summary>Intervals that are far from any whole number of cells, 0 to 1. Negative when the cell is unknown.</summary>
        public double Unclear { get; private set; }

        public int Revolution { get { return revolution; } set { revolution = value; Prepare(); } }

        public void ShowMessage(string text) { stream = null; analysis = null; message = text; Prepare(); }

        /// <summary>a can be null: the track has no known sectors then.</summary>
        public void ShowTrack(string name, FluxStream s, TrackAnalysis a)
        {
            stream = s; analysis = a;
            if (revolution > Revolutions) revolution = 0;
            title = name;
            Prepare();
            from = 0; to = length;
        }

        void Prepare()
        {
            List<float> x = new List<float>(), y = new List<float>();
            marks = new List<Mark>(); lanes = 1; Unclear = -1;
            if (stream != null)
            {
                double[] index = stream.IndexTime;
                double whole = 0;
                foreach (int f in stream.Flux) whole += f;
                // Without two index pulses the whole capture is shown as it is.
                double[] turns = index.Length >= 2 ? index : new double[] { 0, whole };
                int first = revolution == 0 ? 0 : revolution - 1, last = revolution == 0 ? turns.Length - 2 : revolution - 1;
                length = 1;
                for (int r = first; r <= last; r++) length = Math.Max(length, Ms(turns[r + 1] - turns[r]));
                double t = 0; int turn = first;
                foreach (int f in stream.Flux)
                {
                    t += f;
                    while (turn <= last && t > turns[turn + 1]) turn++;
                    if (turn > last) break;
                    if (t <= turns[turn]) continue;
                    x.Add((float)Ms(t - turns[turn])); y.Add((float)(f / FluxStream.TicksPerUs));
                }
                List<float> sorted = new List<float>(y); sorted.Sort();
                double usual = sorted.Count == 0 ? 8 : sorted[(int)(sorted.Count * 0.995)] * 1.15;
                top = usual <= 5 ? 5 : usual <= 10 ? 10 : usual <= 15 ? 15 : 20;
                if (analysis != null && analysis.Best().Count > 0) { FindMarks(turns, first, last); MeasureClarity(y, analysis.CellUs); }
            }
            at = x.ToArray(); us = y.ToArray();
            if (to > length || from >= to) { from = 0; to = length; }
            Redraw();
        }

        static double Ms(double ticks) { return ticks / FluxStream.TicksPerUs / 1000; }

        /// <summary>Places the sectors of the revolutions shown. With all of them, a sector is unstable when only some copies are good.</summary>
        void FindMarks(double[] turns, int first, int last)
        {
            Dictionary<int, int> known = new Dictionary<int, int>();
            foreach (Sector s in analysis.Sectors)
            {
                if (!s.HeaderOk) continue;
                int r = first;
                while (r <= last && s.Start > turns[r + 1]) r++;
                if (r > last || s.Start < turns[r]) continue;
                TrackState state = s.DataOk ? TrackState.Good : TrackState.Bad;
                int k;
                if (revolution == 0 && known.TryGetValue(s.Key, out k) && Math.Abs(marks[k].From - Ms(s.Start - turns[r])) < 5)
                {
                    if (marks[k].State != state) { Mark m = marks[k]; m.State = TrackState.Unstable; marks[k] = m; }
                    continue;
                }
                Mark n = new Mark();
                n.From = Ms(s.Start - turns[r]); n.To = Ms(s.End - turns[r]); n.Number = s.R; n.State = state;
                known[s.Key] = marks.Count;
                marks.Add(n);
            }
            double[] free = new double[3];
            marks.Sort(delegate(Mark x, Mark y) { return x.From.CompareTo(y.From); });
            for (int i = 0; i < marks.Count; i++)
            {
                Mark m = marks[i];
                while (m.Lane < free.Length - 1 && free[m.Lane] > m.From) m.Lane++;
                free[m.Lane] = m.To; marks[i] = m;
                lanes = Math.Max(lanes, m.Lane + 1);
            }
        }

        void MeasureClarity(List<float> y, double cell)
        {
            // The drive speed changes the length of the cell a little.
            double sum = 0; int n = 0, unclear = 0;
            foreach (float v in y)
            {
                double k = Math.Round(v / cell);
                if (k < 1 || k > 5 || Math.Abs(v / cell - k) > 0.25) continue;
                sum += v / k; n++;
            }
            if (n == 0) return;
            cell = sum / n;
            foreach (float v in y) if (Math.Abs(v / cell - Math.Round(v / cell)) > 0.3) unclear++;
            Unclear = (double)unclear / y.Count;
        }

        void Redraw()
        {
            if (cache != null) { cache.Dispose(); cache = null; }
            Invalidate();
        }

        // ---------------------------------------------------------------- drawing

        const int MarkHeight = 13;
        int StripHeight { get { return MarkHeight * lanes; } }
        Rectangle Plot
        {
            get
            {
                int side = Math.Max(60, Math.Min(150, Width / 6)), h = Font.Height;
                return new Rectangle(34, h + 6, Math.Max(10, Width - 34 - side - 10), Math.Max(10, Height - h - 6 - StripHeight - h - 8));
            }
        }

        int X(double ms) { Rectangle p = Plot; return p.Left + (int)((ms - from) / (to - from) * p.Width); }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Redraw(); }

        /// <summary>Darker where more intervals fall. Those longer than the axis are on its upper edge.</summary>
        void Render()
        {
            Rectangle p = Plot;
            int w = p.Width, h = p.Height, shown = 0;
            int[] count = new int[w * h];
            bars = new int[h];
            for (int i = 0; i < at.Length; i++) if (at[i] >= from && at[i] <= to) shown++;
            int size = shown < 3000 ? 3 : shown < 20000 ? 2 : 1, most = 1;
            for (int i = 0; i < at.Length; i++)
            {
                if (at[i] < from || at[i] > to) continue;
                int x = (int)((at[i] - from) / (to - from) * (w - 1)), y = h - 1 - (int)(Math.Min(us[i], top) / top * (h - 1));
                bars[y]++;
                for (int a = 0; a < size && y + a < h; a++)
                    for (int b = 0; b < size && x + b < w; b++) most = Math.Max(most, ++count[(y + a) * w + x + b]);
            }
            int[] pixels = new int[w * h];
            double scale = Math.Log(Math.Min(most, 60) + 1);
            for (int i = 0; i < pixels.Length; i++)
            {
                if (count[i] == 0) { pixels[i] = 0; continue; } // transparent, over the grid
                double k = most == 1 ? 0.6 : Math.Min(1, Math.Log(count[i] + 1) / scale);
                pixels[i] = Color.FromArgb(Mix(Light.R, Dark.R, k), Mix(Light.G, Dark.G, k), Mix(Light.B, Dark.B, k)).ToArgb();
            }
            cache = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData d = cache.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            Marshal.Copy(pixels, 0, d.Scan0, pixels.Length);
            cache.UnlockBits(d);
        }

        static int Mix(int a, int b, double k) { return (int)(a + (b - a) * k); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (stream == null)
            {
                TextRenderer.DrawText(g, message, Font, ClientRectangle, SystemColors.GrayText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }
            Rectangle p = Plot;
            if (cache == null) Render();
            Rectangle side = new Rectangle(p.Right + 8, p.Top, Math.Max(1, Width - p.Right - 12), p.Height);
            using (Pen grid = new Pen(Grid))
            {
                int step = top <= 5 ? 1 : top <= 10 ? 2 : 5;
                if (p.Height / (top / step) < Font.Height) step *= 2;
                for (int v = 0; v <= top; v += step)
                {
                    int y = p.Bottom - 1 - (int)(v / top * (p.Height - 1));
                    g.DrawLine(grid, p.Left, y, p.Right, y); g.DrawLine(grid, side.Left, y, side.Right, y);
                    TextRenderer.DrawText(g, v == 0 ? "us" : v.ToString(), Font, new Rectangle(0, y - Font.Height / 2, p.Left - 2, Font.Height), SystemColors.GrayText, TextFormatFlags.Right | TextFormatFlags.NoPadding);
                }
                double range = to - from, tick = Math.Pow(10, Math.Floor(Math.Log10(range)));
                if (range / tick < 2) tick /= 5; else if (range / tick < 5) tick /= 2;
                for (double v = Math.Ceiling(from / tick) * tick; v <= to; v += tick)
                {
                    int x = X(v);
                    if (x > p.Right - 40) break;
                    g.DrawLine(grid, x, p.Top, x, p.Bottom);
                    TextRenderer.DrawText(g, v.ToString("0.###"), Font, new Point(x - 2, p.Bottom + StripHeight + 3), SystemColors.GrayText, TextFormatFlags.NoPadding);
                }
                TextRenderer.DrawText(g, "ms", Font, new Point(p.Right - 18, p.Bottom + StripHeight + 3), SystemColors.GrayText, TextFormatFlags.NoPadding);
            }
            g.DrawImageUnscaled(cache, p.Location);
            int most = 1;
            foreach (int b in bars) most = Math.Max(most, b);
            using (Pen bar = new Pen(Color.FromArgb(37, 125, 224)))
                for (int y = 0; y < bars.Length; y++) if (bars[y] > 0) g.DrawLine(bar, side.Left, side.Top + y, side.Left + Math.Max(1, (int)((long)bars[y] * (side.Width - 1) / most)), side.Top + y);
            DrawMarks(g, p);
            DrawHeader(g, p);
        }

        void DrawMarks(Graphics g, Rectangle p)
        {
            Region old = g.Clip;
            g.SetClip(new Rectangle(p.Left, p.Bottom, p.Width, StripHeight + 2));
            foreach (Mark m in marks)
            {
                if (m.To < from || m.From > to) continue;
                int y = p.Bottom + 2 + m.Lane * MarkHeight;
                Rectangle r = Rectangle.FromLTRB(X(m.From), y, Math.Max(X(m.From) + 2, X(m.To) - 1), y + MarkHeight - 1);
                using (Brush b = new SolidBrush(TrackMap.ColorOf(m.State))) g.FillRectangle(b, r);
                // Not by colour alone: a sector with errors also has a mark.
                string t = m.Number + (m.State == TrackState.Bad ? "!" : m.State == TrackState.Unstable ? "?" : "");
                if (TextRenderer.MeasureText(t, Font, Size.Empty, TextFormatFlags.NoPadding).Width < r.Width)
                    TextRenderer.DrawText(g, t, Font, r, Color.Black, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);
            }
            g.Clip = old;
        }

        void DrawHeader(Graphics g, Rectangle p)
        {
            string s = title;
            if (Unclear >= 0) s += string.Format(" - unclear intervals: {0:0.0}%", Unclear * 100);
            if (p.Contains(mouse) && !dragging)
            {
                double ms = from + (mouse.X - p.Left) * (to - from) / p.Width, y = (p.Bottom - 1 - mouse.Y) * top / Math.Max(1, p.Height - 1);
                s = string.Format("{0:0.00} ms, {1:0.00} us", ms, y);
                foreach (Mark m in marks)
                    if (ms >= m.From && ms <= m.To) s += string.Format(" - sector {0}, {1}", m.Number, m.State == TrackState.Good ? "good" : m.State == TrackState.Bad ? "bad" : "unstable");
                using (Pen c = new Pen(Color.FromArgb(120, 120, 120))) { g.DrawLine(c, mouse.X, p.Top, mouse.X, p.Bottom); g.DrawLine(c, p.Left, mouse.Y, Width - 4, mouse.Y); }
            }
            TextRenderer.DrawText(g, s, Font, new Rectangle(4, 2, Width - 8, Font.Height + 2), SystemColors.ControlText, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
        }

        // ---------------------------------------------------------------- mouse

        /// <summary>Shows a part of the revolution, in ms.</summary>
        public void Zoom(double first, double last)
        {
            double range = Math.Max(0.2, Math.Min(length, last - first));
            from = Math.Max(0, Math.Min(length - range, first)); to = from + range;
            Redraw();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Rectangle p = Plot;
            if (stream == null || e.Delta == 0) return;
            double k = e.Delta > 0 ? 0.7 : 1 / 0.7, place = Math.Max(0, Math.Min(1, (double)(e.X - p.Left) / p.Width)), here = from + place * (to - from), range = (to - from) * k;
            Zoom(here - place * range, here + (1 - place) * range);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (stream != null && e.Button == MouseButtons.Left) { dragging = true; dragX = e.X; dragFrom = from; }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); dragging = false; Invalidate(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            mouse = e.Location;
            if (dragging && e.X != dragX && to - from < length)
            {
                double move = (dragX - e.X) * (to - from) / Plot.Width;
                Zoom(dragFrom + move, dragFrom + move + to - from);
            }
            else Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mouse = new Point(-1, -1); Invalidate(); }

        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (stream != null) Zoom(0, length); }

        protected override void Dispose(bool disposing) { if (disposing && cache != null) cache.Dispose(); base.Dispose(disposing); }
    }
}
