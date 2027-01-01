// Copyright (c) 2026 Giuseppe Papa

using System.Drawing;
using System.Drawing.Drawing2D;

namespace KryoFluxGui
{
    /// <summary>The pictures of the large buttons of the Files page, 32 x 32.</summary>
    static class PageIcons
    {
        static readonly Color Ink = Color.FromArgb(38, 60, 92);

        static Bitmap Draw(System.Action<Graphics, Pen> draw)
        {
            Bitmap b = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(b))
            using (Pen ink = new Pen(Ink, 2))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                draw(g, ink);
            }
            return b;
        }

        /// <summary>An open folder with a magnifying glass: read the files of the floppy.</summary>
        public static Bitmap ListFiles()
        {
            return Draw(delegate(Graphics g, Pen ink)
            {
                Point[] folder = { new Point(2, 6), new Point(11, 6), new Point(14, 9), new Point(28, 9), new Point(28, 25), new Point(2, 25) };
                using (Brush b = new SolidBrush(Color.FromArgb(250, 200, 84))) g.FillPolygon(b, folder);
                g.DrawPolygon(ink, folder);
                g.FillEllipse(Brushes.White, 13, 13, 12, 12);
                g.DrawEllipse(ink, 13, 13, 12, 12);
                using (Pen handle = new Pen(Ink, 4)) { handle.StartCap = handle.EndCap = LineCap.Round; g.DrawLine(handle, 24, 24, 29, 29); }
            });
        }

        /// <summary>A sheet with lines and an arrow that points down: save the list as a text.</summary>
        public static Bitmap SaveList()
        {
            return Draw(delegate(Graphics g, Pen ink)
            {
                Point[] sheet = { new Point(4, 2), new Point(18, 2), new Point(24, 8), new Point(24, 29), new Point(4, 29) };
                g.FillPolygon(Brushes.White, sheet);
                g.DrawPolygon(ink, sheet);
                using (Pen line = new Pen(Color.FromArgb(120, 140, 168), 2)) foreach (int y in new int[] { 9, 14, 19, 24 }) g.DrawLine(line, 8, y, y == 9 ? 16 : 20, y);
                Point[] arrow = { new Point(21, 15), new Point(26, 15), new Point(26, 22), new Point(31, 22), new Point(23, 31), new Point(16, 22), new Point(21, 22) };
                using (Brush b = new SolidBrush(Color.FromArgb(47, 125, 62))) g.FillPolygon(b, arrow);
            });
        }
    }
}
