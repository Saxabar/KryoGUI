// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>Track grid of both sides: 84 tracks per side, coloured by state.</summary>
    public sealed class TrackMap : Control
    {
        const int Columns = 12, Rows = 7, Tracks = 84;
        public const int Keys = Tracks * 2;
        readonly TrackState[] state = new TrackState[Tracks * 2];
        readonly TrackAnalysis[] analysis = new TrackAnalysis[Tracks * 2];
        int selected = -1;
        ICollection<int> marked = new int[0];
        public event Action<int> SelectionChanged;

        public TrackMap()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = SystemColors.Window;
        }

        public static Color ColorOf(TrackState s)
        {
            switch (s)
            {
                case TrackState.Active: return Color.FromArgb(255, 213, 79);
                case TrackState.Captured: return Color.FromArgb(144, 190, 235);
                case TrackState.Good: case TrackState.Verified: return Color.FromArgb(102, 187, 106);
                case TrackState.Unstable: return Color.FromArgb(255, 167, 38);
                case TrackState.Bad: return Color.FromArgb(229, 83, 80);
                case TrackState.Unformatted: return Color.FromArgb(189, 189, 189);
                case TrackState.Written: return Color.FromArgb(149, 117, 205);
                default: return Color.FromArgb(240, 240, 240);
            }
        }

        public static string NameOf(TrackState s)
        {
            switch (s)
            {
                case TrackState.Active: return "In progress";
                case TrackState.Captured: return "Captured";
                case TrackState.Good: return "Good";
                case TrackState.Verified: return "Verified";
                case TrackState.Unstable: return "Unstable";
                case TrackState.Bad: return "Errors";
                case TrackState.Unformatted: return "Unformatted";
                case TrackState.Written: return "Written";
                default: return "-";
            }
        }

        public void Clear()
        {
            Array.Clear(state, 0, state.Length);
            Array.Clear(analysis, 0, analysis.Length);
            selected = -1;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(-1);
        }

        /// <summary>key = track * 2 + side</summary>
        public void Set(int key, TrackState s)
        {
            if (key < 0 || key >= state.Length) return;
            state[key] = s;
            Invalidate();
        }

        public TrackState Get(int key) { return state[key]; }

        public TrackAnalysis AnalysisOf(int key) { return key < 0 ? null : analysis[key]; }

        /// <summary>The sector analysis refines, but never hides, an error reported by DTC.</summary>
        public void SetAnalysis(int key, TrackAnalysis a)
        {
            if (key < 0 || key >= state.Length) return;
            analysis[key] = a;
            if (a != null && a.Best().Count > 0)
            {
                if (a.BadCount > 0) state[key] = TrackState.Bad;
                else if (state[key] != TrackState.Bad) state[key] = a.UnstableCount > 0 ? TrackState.Unstable : TrackState.Good;
            }
            Invalidate();
        }

        public int Selected { get { return selected; } }

        /// <summary>Tracks to put in evidence, those of the files selected in the Files page. Clear leaves them.</summary>
        public ICollection<int> Marked { get { return marked; } set { marked = value; Invalidate(); } }

        public List<int> Doubtful()
        {
            List<int> l = new List<int>();
            for (int i = 0; i < state.Length; i++) if (state[i] == TrackState.Bad || state[i] == TrackState.Unstable) l.Add(i);
            return l;
        }

        public int Count(TrackState s) { int n = 0; foreach (TrackState x in state) if (x == s) n++; return n; }

        Rectangle CellAt(int key)
        {
            int side = key % 2, t = key / 2, top = Font.Height + 6, gap = 14;
            int w = Math.Max(12, (Width - gap - 8) / 2 / Columns), h = Math.Max(12, (Height - top - Font.Height - 14) / Rows);
            return new Rectangle(4 + side * (w * Columns + gap) + t % Columns * w, top + t / Columns * h, w - 2, h - 2);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            for (int side = 0; side < 2; side++)
                g.DrawString("Side " + side, Font, SystemBrushes.ControlText, CellAt(side).Left - 2, 3);
            using (StringFormat f = new StringFormat())
            {
                f.Alignment = f.LineAlignment = StringAlignment.Center;
                f.FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip; // both digits also in narrow cells
                for (int k = 0; k < state.Length; k++)
                {
                    Rectangle r = CellAt(k);
                    using (Brush b = new SolidBrush(ColorOf(state[k]))) g.FillRectangle(b, r);
                    if (marked.Contains(k)) using (Pen p = new Pen(Color.FromArgb(21, 101, 192), 3)) g.DrawRectangle(p, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
                    if (k == selected) using (Pen p = new Pen(Color.Black, 2)) g.DrawRectangle(p, r);
                    g.DrawString((k / 2).ToString("00"), Font, Brushes.Black, r, f);
                }
            }
            float x = 4; int y = Height - Font.Height - 5;
            foreach (TrackState s in new TrackState[] { TrackState.Good, TrackState.Unstable, TrackState.Bad, TrackState.Captured, TrackState.Written, TrackState.Unformatted, TrackState.Active })
            {
                if (s == TrackState.Active && Count(s) == 0) continue; // only while DTC works
                using (Brush b = new SolidBrush(ColorOf(s))) g.FillRectangle(b, x, y + 2, 10, 10);
                string t = NameOf(s) + " " + Count(s);
                g.DrawString(t, Font, SystemBrushes.ControlText, x + 12, y);
                x += g.MeasureString(t, Font).Width + 18;
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int k = KeyAt(e.Location);
            if (k >= 0) Select(k);
        }

        /// <summary>The track at a point, -1 when there is none.</summary>
        public int KeyAt(Point p)
        {
            for (int k = 0; k < state.Length; k++) if (CellAt(k).Contains(p)) return k;
            return -1;
        }

        public void Select(int key)
        {
            selected = key;
            Invalidate();
            if (SelectionChanged != null) SelectionChanged(key);
        }
    }
}
