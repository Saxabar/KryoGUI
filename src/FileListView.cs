// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>
    /// The list of the files of a disk. The tag of a row is its DiskFile, or its path for a folder. The user chooses the
    /// columns with the right button on their titles, and can drag them to another place.
    /// </summary>
    sealed class FileListView : ListView
    {
        static readonly string[] Keys = { "name", "size", "date", "attributes", "crc32" }, Titles = { "Name", "Size", "Date", "Attributes", "CRC32" };
        static readonly int[] Usual = { 170, 70, 110, 70, 70 };

        readonly ContextMenuStrip titles = new ContextMenuStrip();
        readonly int[] widths = (int[])Usual.Clone();
        List<string> shown = new List<string>(Keys);    // from left to right
        bool filling;

        public FileListView()
        {
            Dock = DockStyle.Fill; View = View.Details; FullRowSelect = true; HideSelection = false; AllowColumnReorder = true;
            titles.Opening += delegate
            {
                titles.Items.Clear();
                Remember();
                for (int i = 1; i < Keys.Length; i++)
                {
                    string key = Keys[i];
                    ToolStripMenuItem m = new ToolStripMenuItem(Titles[i]); m.Checked = shown.Contains(key);
                    m.Click += delegate { Toggle(key); };
                    titles.Items.Add(m);
                }
                titles.Items.Add(new ToolStripSeparator());
                titles.Items.Add("Reset columns", null, delegate { Arrange(""); });
            };
            titles.Items.Add("Name"); // an empty menu would not open
            Build();
        }

        static int Index(string key) { return Array.IndexOf(Keys, key); }

        internal void Toggle(string key)
        {
            Remember();
            if (!shown.Remove(key)) shown.Add(key);
            Build();
        }

        /// <summary>Order, choice and widths of the columns, such as "name,date:110,size:70,-crc32": the last one is hidden.</summary>
        public string Arrangement
        {
            get
            {
                Remember();
                List<string> l = shown.ConvertAll(delegate(string k) { return k == "name" ? k : k + ":" + widths[Index(k)]; });
                foreach (string k in Keys) if (!shown.Contains(k)) l.Add("-" + k);
                return string.Join(",", l.ToArray());
            }
        }

        /// <summary>Applies an Arrangement, the usual one when it is empty or wrong.</summary>
        public void Arrange(string text)
        {
            List<string> l = new List<string>();
            Usual.CopyTo(widths, 0);
            foreach (string part in text.Split(','))
            {
                string[] p = part.Split(':');
                int w, i = Index(p[0]);
                if (i < 0 || l.Contains(p[0])) continue;
                l.Add(p[0]);
                if (p.Length > 1 && int.TryParse(p[1], out w) && w >= 20 && w <= 1000) widths[i] = w;
            }
            if (!text.Contains("crc32")) l.Add("crc32"); // saved by a version without this column
            shown = l.Contains("name") ? l : new List<string>(Keys);
            Build();
        }

        /// <summary>Takes the order and the widths that the user has given.</summary>
        void Remember()
        {
            List<ColumnHeader> l = new List<ColumnHeader>();
            foreach (ColumnHeader c in Columns) { l.Add(c); widths[Index((string)c.Tag)] = c.Width; }
            l.Sort(delegate(ColumnHeader a, ColumnHeader b) { return a.DisplayIndex.CompareTo(b.DisplayIndex); });
            shown = l.ConvertAll(delegate(ColumnHeader c) { return (string)c.Tag; });
        }

        void Build()
        {
            BeginUpdate();
            filling = true;
            Columns.Clear();
            // The name is always the first one for Windows, wherever it is shown.
            List<string> order = new List<string>(shown);
            order.Remove("name"); order.Insert(0, "name");
            foreach (string k in order)
            {
                ColumnHeader c = Columns.Add(Titles[Index(k)], widths[Index(k)], k == "size" ? HorizontalAlignment.Right : HorizontalAlignment.Left);
                c.Tag = k;
            }
            for (int i = 0; i < shown.Count; i++) foreach (ColumnHeader c in Columns) if ((string)c.Tag == shown[i]) c.DisplayIndex = i;
            foreach (ListViewItem i in Items) Fill(i);
            filling = false;
            FitName();
            EndUpdate();
        }

        void Fill(ListViewItem i)
        {
            while (i.SubItems.Count > 1) i.SubItems.RemoveAt(1);
            string[] all = (string[])i.SubItems[0].Tag;
            foreach (ColumnHeader c in Columns) if (c.Index > 0) i.SubItems.Add(all[Index((string)c.Tag)]);
        }

        public static string Date(DateTime? t) { return t == null ? "" : t.Value.ToString("yyyy-MM-dd HH:mm"); }

        public void AddRow(object tag, string name, string size, DateTime? time, int attributes, string checksum)
        {
            ListViewItem i = new ListViewItem(name);
            i.Tag = tag;
            i.SubItems[0].Tag = new string[] { name, size, Date(time), FatVolume.AttributeText(attributes), checksum };
            Fill(i);
            Items.Add(i);
        }

        /// <summary>The name takes the room left by the other columns and by the vertical bar, which may appear later.</summary>
        public void FitName()
        {
            if (filling || Columns.Count == 0) return;
            int others = 0;
            foreach (ColumnHeader c in Columns) if (c.Index > 0) others += c.Width;
            filling = true;
            Columns[0].Width = Math.Max(90, Width - SystemInformation.VerticalScrollBarWidth - others - 6);
            filling = false;
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); FitName(); }

        protected override void WndProc(ref Message m)
        {
            // The titles are another window, but this one gets their right click.
            if (m.Msg == 0x7B && m.LParam != (IntPtr)(-1))
            {
                Rectangle r;
                int at = unchecked((int)(long)m.LParam);
                Point p = new Point((short)at, (short)(at >> 16));
                if (GetWindowRect(SendMessage(Handle, 0x101F, IntPtr.Zero, IntPtr.Zero), out r) && p.X >= r.X && p.X < r.Width && p.Y >= r.Y && p.Y < r.Height)
                {
                    titles.Show(p);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        // The rectangle gets left, top, right and bottom.
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Rectangle r);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);
    }
}
