// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>The readings of a sector in hexadecimal. The bytes that change from one to another are in evidence.</summary>
    public sealed class SectorViewer : Form
    {
        internal readonly ComboBox reading = new ComboBox(), encoding = new ComboBox();
        internal readonly HexView hex;
        internal readonly Label info = new Label();
        readonly List<Sector> readings = new List<Sector>();
        internal bool[] Marks; // bytes that are not the same in all the readings, null with one reading

        public SectorViewer(Font mono)
        {
            ClientSize = new Size(700, 560); MinimumSize = new Size(480, 260);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; KeyPreview = true;
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top; bar.AutoSize = true; bar.WrapContents = false; bar.Padding = new Padding(4);
            reading.DropDownStyle = encoding.DropDownStyle = ComboBoxStyle.DropDownList;
            reading.Width = 330; encoding.Width = 180; encoding.Items.AddRange(FileViewer.CodeNames);
            bar.Controls.AddRange(new Control[] { reading, encoding });
            info.Dock = DockStyle.Bottom; info.Height = Font.Height * 2 + 10; info.Padding = new Padding(6, 4, 6, 2);
            hex = new HexView(mono);
            Controls.Add(hex); Controls.Add(bar); Controls.Add(info);
            reading.SelectedIndexChanged += delegate { ShowReading(); };
            encoding.SelectedIndexChanged += delegate { ShowReading(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        }

        /// <summary>The list has all the readings of a sector, those without data too. The best one is chosen.</summary>
        public void ShowSector(string title, List<Sector> all, int codePage)
        {
            Text = title;
            readings.Clear();
            foreach (Sector s in all) if (s.Data != null && !s.Undecoded) readings.Add(s);
            if (readings.Count == 0) throw new ArgumentException("This sector has no data.");
            Marks = Compare(readings);
            bool twice = false;
            HashSet<int> turns = new HashSet<int>();
            foreach (Sector s in all) twice |= !turns.Add(s.Revolution);

            int best = Math.Max(0, readings.FindIndex(delegate(Sector s) { return s.DataOk; })), good = 0, changing = 0;
            reading.BeginUpdate();
            reading.Items.Clear();
            foreach (Sector s in readings)
            {
                if (s.DataOk) good++;
                int other = 0;
                for (int i = 0; i < s.Data.Length && i < readings[best].Data.Length; i++) if (s.Data[i] != readings[best].Data[i]) other++;
                // With one reading, as in an image, there is no revolution to tell.
                string name = all.Count == 1 ? "Content" : "Revolution " + s.Revolution;
                reading.Items.Add(name + (s.DataOk ? ": good" : ": bad CRC") + (s.Deleted ? ", deleted" : "") + (s == readings[best] ? readings.Count > 1 ? " (shown first)" : "" : other == 0 ? ", same data" : ", " + other + " bytes differ"));
            }
            reading.EndUpdate();
            if (Marks != null) foreach (bool b in Marks) if (b) changing++;
            info.Text = readings[best].Data.Length + " bytes. " + (readings.Count == 1 ? "There is one reading, so nothing to compare."
                : string.Format("{0} readings, {1} good. {2}", readings.Count, good, changing == 0 ? "The data never changes." : (changing == 1 ? "1 byte changes from one reading to another: it is" : changing + " bytes change from one reading to another: they are") + " in orange."));
            if (changing > 0 && twice) info.Text += "\r\nThis number is on the track more than once: the bytes can be those of different sectors.";
            else if (changing > 0) info.Text += "\r\nAfter a damaged point the following bytes can be shifted, and change as well.";
            encoding.SelectedIndex = -1; reading.SelectedIndex = -1;
            encoding.SelectedIndex = Math.Max(0, Array.IndexOf(FileViewer.CodePages, codePage));
            reading.SelectedIndex = best;
            // The changing bytes can be out of the window.
            shown = false; ShowFirstMark();
        }

        /// <summary>Tells the bytes that are not the same in every reading.</summary>
        public static bool[] Compare(List<Sector> readings)
        {
            if (readings.Count < 2) return null;
            int size = 0;
            foreach (Sector s in readings) size = Math.Max(size, s.Data.Length);
            bool[] r = new bool[size];
            byte[] first = readings[0].Data;
            foreach (Sector s in readings)
                for (int i = 0; i < size; i++)
                    if (i >= s.Data.Length || i >= first.Length || s.Data[i] != first[i]) r[i] = true;
            return r;
        }

        bool shown;

        void ShowFirstMark()
        {
            int first = Marks == null ? 0 : Math.Max(0, Array.IndexOf(Marks, true));
            if (!hex.IsHandleCreated || shown || hex.VirtualListSize == 0) return;
            shown = true;
            hex.EnsureVisible(Math.Min(hex.VirtualListSize - 1, first / 16 + 4));
            hex.EnsureVisible(Math.Max(0, Math.Min(hex.VirtualListSize - 1, first / 16 - 2)));
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); ShowFirstMark(); }

        void ShowReading()
        {
            if (reading.SelectedIndex >= 0 && encoding.SelectedIndex >= 0)
                hex.ShowBytes(readings[reading.SelectedIndex].Data, Marks, FileViewer.CodingAt(encoding.SelectedIndex));
        }
    }
}
