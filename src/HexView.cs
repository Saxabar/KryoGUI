// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>Bytes in hexadecimal and as characters, some of them with a coloured background.</summary>
    public sealed class HexView : ListView
    {
        const int RowBytes = 16;
        internal static readonly Color MarkColor = Color.FromArgb(255, 183, 77);

        byte[] data = new byte[0];
        bool[] marks;
        Color[] backs;
        Encoding coding = Encoding.ASCII;
        readonly int letter; // width of a character

        public HexView(Font mono)
        {
            Font = mono; View = View.Details; FullRowSelect = true; HeaderStyle = ColumnHeaderStyle.Nonclickable; Dock = DockStyle.Fill;
            letter = Width10(new string('0', 20)) - Width10(new string('0', 10));
            letter = Math.Max(1, (letter + 5) / 10);
            Columns.Add("Offset", letter * 9 + 12); Columns.Add("Hexadecimal", letter * 49 + 12); Columns.Add("Text", letter * 17 + 12);
            OwnerDraw = true; DoubleBuffered = true;
            // Virtual: a file as large as the disk opens at once.
            VirtualMode = true;
            RetrieveVirtualItem += delegate(object s, RetrieveVirtualItemEventArgs e) { e.Item = new ListViewItem(Row(data, e.ItemIndex * RowBytes, coding)); };
            DrawColumnHeader += delegate(object s, DrawListViewColumnHeaderEventArgs e) { e.DrawDefault = true; };
            DrawSubItem += DrawBytes;
        }

        int Width10(string s) { return TextRenderer.MeasureText(s, Font, Size.Empty, TextFormatFlags.NoPadding).Width; }

        /// <summary>marked can be null, or has one value for each byte.</summary>
        public void ShowBytes(byte[] bytes, bool[] marked, Encoding characters) { ShowBytes(bytes, marked, characters, null); }

        /// <summary>colours can be null, or has the background of each byte; the marked ones have their own.</summary>
        internal void ShowBytes(byte[] bytes, bool[] marked, Encoding characters, Color[] colours)
        {
            data = bytes; marks = marked; coding = characters; backs = colours;
            VirtualListSize = (data.Length + RowBytes - 1) / RowBytes;
            Invalidate();
        }

        void DrawBytes(object sender, DrawListViewSubItemEventArgs e)
        {
            bool selected = SelectedIndices.Contains(e.ItemIndex);
            e.Graphics.FillRectangle(selected ? SystemBrushes.Highlight : SystemBrushes.Window, e.Bounds);
            Color ink = selected ? SystemColors.HighlightText : SystemColors.WindowText;
            int left = e.Bounds.X + 5, at = e.ItemIndex * RowBytes;
            string text = e.SubItem.Text;
            if (e.ColumnIndex > 0 && (marks != null || backs != null))
                for (int i = 0; i < RowBytes && at + i < data.Length; i++)
                {
                    bool mark = marks != null && at + i < marks.Length && marks[at + i];
                    if (!mark && (backs == null || selected)) continue;
                    using (Brush b = new SolidBrush(mark ? MarkColor : backs[at + i]))
                        e.Graphics.FillRectangle(b, e.ColumnIndex == 1 ? left + Place(i) * letter - 1 : left + i * letter, e.Bounds.Y, e.ColumnIndex == 1 ? letter * (mark ? 2 : 3) + (mark ? 2 : 0) : letter, e.Bounds.Height);
                }
            // One character at a time only in the last column, where the font may not have some of them.
            TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            if (e.ColumnIndex < 2) TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(left, e.Bounds.Y, e.Bounds.Width, e.Bounds.Height), ink, flags);
            else for (int i = 0; i < text.Length; i++) TextRenderer.DrawText(e.Graphics, text.Substring(i, 1), Font, new Rectangle(left + i * letter, e.Bounds.Y, letter * 2, e.Bounds.Height), ink, flags);
        }

        /// <summary>Position of a byte in the hexadecimal column, in characters.</summary>
        static int Place(int i) { return i * 3 + (i > 7 ? 1 : 0); }

        /// <summary>Offset, bytes and characters of a row.</summary>
        public static string[] Row(byte[] b, int at, Encoding coding)
        {
            int count = Math.Min(RowBytes, b.Length - at);
            StringBuilder h = new StringBuilder(), t = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                if (i > 0) h.Append(i == 8 ? "  " : " ");
                h.Append(b[at + i].ToString("X2", CultureInfo.InvariantCulture));
                // One character for each byte, so that they stay aligned: no double-byte characters here.
                string c = coding.IsSingleByte || b[at + i] < 128 ? coding.GetString(b, at + i, 1) : ".";
                t.Append(char.IsControl(c[0]) ? '.' : c[0]);
            }
            return new string[] { at.ToString("X6", CultureInfo.InvariantCulture), h.ToString(), t.ToString() };
        }
    }
}
