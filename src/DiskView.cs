// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>
    /// The two sides of the disk as circles, with the first track outside. Every sector is an arc in its real position from
    /// the index, which is at the top. The colours are those of the track map, which gives the data.
    /// </summary>
    public sealed class DiskView : Control
    {
        struct Arc { public double From, To; public int Number; public TrackState State; } // parts of a turn

        const double Hole = 0.28; // part of the radius without tracks
        readonly TrackMap map;
        readonly Dictionary<TrackAnalysis, List<Arc>> known = new Dictionary<TrackAnalysis, List<Arc>>();
        Bitmap cache;
        int rings = 80;
        string under = "";
        bool plain; // without the marks of the selected tracks

        public DiskView(TrackMap source)
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = SystemColors.Window;
            map = source;
            map.Invalidated += MapChanged;
        }

        void MapChanged(object sender, InvalidateEventArgs e) { Drop(); Invalidate(); }

        void Drop() { if (cache != null) { cache.Dispose(); cache = null; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { map.Invalidated -= MapChanged; Drop(); }
            base.Dispose(disposing);
        }

        protected override void OnSizeChanged(EventArgs e) { Drop(); base.OnSizeChanged(e); }

        /// <summary>The track and the sector at the last position of the mouse.</summary>
        public string Under { get { return under; } }

        int Radius { get { return Math.Max(20, Math.Min((Width - 24) / 4, (Height - 2 * Font.Height - 14) / 2)); } }

        Point Centre(int side) { return new Point(Width / 4 + side * (Width / 2), Font.Height + 6 + Radius); }

        /// <summary>Distance of the outer edge of a track from the centre.</summary>
        double Edge(int track) { return Radius * (1 - (1 - Hole) * track / rings); }

        List<Arc> ArcsOf(TrackAnalysis a)
        {
            List<Arc> l;
            if (known.TryGetValue(a, out l)) return l;
            l = new List<Arc>();
            Dictionary<int, int> places = new Dictionary<int, int>();
            double[] t = a.IndexTime;
            foreach (Sector s in a.Sectors)
            {
                if (!s.HeaderOk || t == null || t.Length < 2) continue;
                int r = 0;
                while (r < t.Length - 2 && s.Start > t[r + 1]) r++;
                double turn = t[r + 1] - t[r], from = (s.Start - t[r]) / turn;
                if (turn <= 0 || from < 0 || from >= 1) continue;
                TrackState state = s.DataOk || s.HeaderOnly ? TrackState.Good : TrackState.Bad;
                int k;
                if (places.TryGetValue(s.Key, out k))
                {
                    Arc old = l[k];
                    if (old.State != state) { old.State = TrackState.Unstable; l[k] = old; }
                    continue;
                }
                Arc n = new Arc();
                n.From = from; n.To = Math.Min(from + 1, (s.End - t[r]) / turn); n.Number = s.R; n.State = state;
                places[s.Key] = l.Count;
                l.Add(n);
            }
            known[a] = l;
            return l;
        }

        void DrawDisk(Graphics g)
        {
            rings = 40;
            for (int k = 0; k < TrackMap.Keys; k++) if (map.Get(k) != TrackState.None || map.AnalysisOf(k) != null) rings = Math.Max(rings, k / 2 + 1);
            if (rings > 42 && rings < 80 || map.Count(TrackState.None) == TrackMap.Keys) rings = 80;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float width = (float)(Edge(0) - Edge(1)), line = width > 5 ? width - 1 : width + 0.8f; // narrow rings overlap, or the background shows through
            for (int side = 0; side < 2; side++)
            {
                Point c = Centre(side);
                g.DrawString("Side " + side, Font, SystemBrushes.ControlText, c.X - Radius, 2);
                for (int track = 0; track < rings; track++)
                {
                    int key = track * 2 + side;
                    float r = (float)(Edge(track) - width / 2);
                    RectangleF box = new RectangleF(c.X - r, c.Y - r, 2 * r, 2 * r);
                    TrackAnalysis a = map.AnalysisOf(key);
                    List<Arc> arcs = a == null ? null : ArcsOf(a);
                    bool sectors = arcs != null && arcs.Count > 0;
                    using (Pen p = new Pen(sectors ? Gap(map.Get(key)) : TrackMap.ColorOf(map.Get(key)), line)) g.DrawEllipse(p, box);
                    if (!sectors) continue;
                    foreach (Arc s in arcs)
                        using (Pen p = new Pen(TrackMap.ColorOf(s.State), line)) g.DrawArc(p, box, (float)(s.From * 360 - 90), (float)Math.Max(0.5, (s.To - s.From) * 360));
                }
                using (Pen p = new Pen(Color.FromArgb(120, 120, 120))) g.DrawLine(p, c.X, c.Y - Radius - 3, c.X, c.Y - Radius + 3); // index
                if (plain) continue;
                foreach (int key in map.Marked) if (key % 2 == side && key / 2 < rings) Ring(g, c, key / 2, Color.FromArgb(21, 101, 192));
                if (map.Selected >= 0 && map.Selected % 2 == side && map.Selected / 2 < rings) Ring(g, c, map.Selected / 2, Color.Black);
            }
        }

        /// <summary>The disk as a picture to save, with its name and what the colours mean.</summary>
        public static Bitmap Picture(TrackMap map, string name)
        {
            const int width = 2000, height = 1080;
            using (Font font = new Font("Segoe UI", 20, GraphicsUnit.Pixel))
            using (DiskView v = new DiskView(map))
            {
                v.Font = font; v.Size = new Size(width, height); v.plain = true;
                Bitmap b = new Bitmap(width, height);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.Clear(Color.White);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    v.DrawDisk(g);
                    float y = height - font.Height - 8, x = width - 12;
                    TrackState[] states = { TrackState.Unformatted, TrackState.Captured, TrackState.Bad, TrackState.Unstable, TrackState.Good };
                    foreach (TrackState s in states)
                    {
                        string t = TrackMap.NameOf(s);
                        x -= g.MeasureString(t, font).Width;
                        g.DrawString(t, font, Brushes.Black, x, y);
                        using (Brush c = new SolidBrush(TrackMap.ColorOf(s))) g.FillRectangle(c, x - 20, y + 6, 16, 16);
                        x -= 40;
                    }
                    using (StringFormat f = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        f.Trimming = StringTrimming.EllipsisCharacter;
                        g.DrawString(name, font, Brushes.Black, new RectangleF(12, y, x - 24, font.Height + 4), f);
                    }
                }
                return b;
            }
        }

        /// <summary>Between the sectors. A doubtful track has its own colour, because the sectors that were not found leave only a gap.</summary>
        static Color Gap(TrackState s) { return TrackMap.ColorOf(s == TrackState.Bad || s == TrackState.Unstable ? s : TrackState.None); }

        void Ring(Graphics g, Point c, int track, Color color)
        {
            using (Pen p = new Pen(color, 1.5f))
                foreach (double edge in new double[] { Edge(track), Edge(track + 1) }) g.DrawEllipse(p, (float)(c.X - edge), (float)(c.Y - edge), (float)(2 * edge), (float)(2 * edge));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 1 || Height < 1) return;
            if (cache == null)
            {
                cache = new Bitmap(Width, Height);
                using (Graphics g = Graphics.FromImage(cache)) { g.Clear(BackColor); DrawDisk(g); }
                // The analyses of the disks shown before are not needed any more.
                if (known.Count > 4 * TrackMap.Keys) known.Clear();
            }
            e.Graphics.DrawImageUnscaled(cache, 0, 0);
            string text = under != "" ? under : "The first track is outside, the index at the top. Click a track to select it.";
            e.Graphics.DrawString(text, Font, SystemBrushes.GrayText, 4, Height - Font.Height - 3);
        }

        /// <summary>Track * 2 + side at a point, or -1, with its place in the turn.</summary>
        int KeyAt(Point p, out double turn)
        {
            turn = 0;
            for (int side = 0; side < 2; side++)
            {
                Point c = Centre(side);
                double x = p.X - c.X, y = p.Y - c.Y, d = Math.Sqrt(x * x + y * y);
                if (d > Radius || d <= Edge(rings)) continue;
                turn = Math.Atan2(x, -y) / (2 * Math.PI);
                if (turn < 0) turn++;
                return Math.Min(rings - 1, (int)((Radius - d) / (Edge(0) - Edge(1)))) * 2 + side;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            double turn; int key = KeyAt(e.Location, out turn);
            string s = "";
            if (key >= 0)
            {
                s = string.Format("Track {0:00}.{1}", key / 2, key % 2);
                TrackAnalysis a = map.AnalysisOf(key);
                string found = "";
                if (a != null) foreach (Arc r in ArcsOf(a)) if (turn >= r.From && turn <= r.To || turn + 1 <= r.To) found = ", sector " + r.Number + ": " + TrackMap.NameOf(r.State).ToLowerInvariant();
                s += found != "" ? found : map.Get(key) == TrackState.None ? "" : ": " + TrackMap.NameOf(map.Get(key)).ToLowerInvariant();
            }
            if (s != under) { under = s; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (under != "") { under = ""; Invalidate(); } }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            double turn; int key = KeyAt(e.Location, out turn);
            if (key >= 0) map.Select(key);
        }
    }
}
