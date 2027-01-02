// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>All the bytes of a track, with the list of its parts: gaps, sync marks, headers and data.</summary>
    public sealed class TrackViewer : Form
    {
        // In the order of TrackBytes.Kind.
        static readonly Color[] Colours = { Color.FromArgb(232, 232, 232), Color.FromArgb(255, 236, 130), Color.FromArgb(176, 212, 255), Color.White, Color.FromArgb(255, 190, 190) };
        static readonly string[] Names = { "Gap", "Sync mark", "Header", "Data", "Bad checksum" };

        internal readonly ComboBox revolution = new ComboBox();
        internal readonly ComboBox view = new ComboBox();
        internal readonly Button save = new Button();
        internal readonly ListView parts = new ListView();
        internal readonly HexView hex;
        internal readonly Label info = new Label();
        internal TrackBytes Track;      // null when there is nothing to show
        FluxStream stream; TrackAnalysis analysis;
        string name = "";
        bool filling, wantsPlain;       // the bytes as they are were chosen while there was another choice
        internal const string Decoded = "Sectors decoded", Plain = "Bytes as on the disk", Clock = "With the clock bits";

        /// <summary>Saves the bytes, given a file name to propose.</summary>
        internal Action<string, byte[]> SaveAs;

        public TrackViewer(Font mono)
        {
            ClientSize = new Size(1080, 620); MinimumSize = new Size(700, 300);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; KeyPreview = true;
            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top; bar.AutoSize = true; bar.WrapContents = false; bar.Padding = new Padding(4);
            revolution.DropDownStyle = ComboBoxStyle.DropDownList; revolution.Width = 130; revolution.Anchor = AnchorStyles.Left;
            view.DropDownStyle = ComboBoxStyle.DropDownList; view.Width = 190; view.Anchor = AnchorStyles.Left;
            save.Text = "Save bytes..."; save.AutoSize = true; save.Padding = new Padding(6, 1, 6, 1); save.Click += delegate { Save(); };
            bar.Controls.AddRange(new Control[] { revolution, view, save });
            for (int i = 0; i <= Colours.Length; i++)
            {
                Label l = new Label(); l.AutoSize = true; l.Anchor = AnchorStyles.Left; l.Padding = new Padding(4, 2, 4, 2); l.BorderStyle = BorderStyle.FixedSingle; l.ForeColor = Color.Black;
                l.BackColor = i < Colours.Length ? Colours[i] : HexView.MarkColor; l.Text = i < Names.Length ? Names[i] : "Changes between revolutions";
                bar.Controls.Add(l);
            }
            parts.View = View.Details; parts.FullRowSelect = true; parts.MultiSelect = false; parts.HideSelection = false; parts.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            parts.Dock = DockStyle.Left; parts.Width = 470;
            string[] titles = { "ms", "Part", "Bytes", "Status" }; int[] widths = { 55, 205, 55, 130 };
            for (int i = 0; i < titles.Length; i++) parts.Columns.Add(titles[i], widths[i]);
            info.Dock = DockStyle.Bottom; info.Height = Font.Height * 2 + 10; info.Padding = new Padding(6, 4, 6, 2);
            hex = new HexView(mono);
            Splitter split = new Splitter(); split.Dock = DockStyle.Left;
            Controls.Add(hex); Controls.Add(split); Controls.Add(parts); Controls.Add(bar); Controls.Add(info);
            new ToolTip().SetToolTip(view, "Amiga, Macintosh and Commodore 64 sectors are encoded once more on the disk: here they can be seen decoded.\r\nThe clock bits make two bytes of each byte of data.");
            revolution.SelectedIndexChanged += delegate { if (!filling) Fill(); };
            view.SelectedIndexChanged += delegate { if (filling) return; if (analysis.Own) wantsPlain = Mode == TrackBytes.Show.Plain; Fill(); };
            parts.SelectedIndexChanged += delegate { GoToPart(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        }

        public void ShowMessage(string title, string text)
        {
            Text = name = title; stream = null; Track = null;
            filling = true; revolution.Items.Clear(); view.Items.Clear(); filling = false;
            revolution.Enabled = view.Enabled = save.Enabled = false;
            parts.Items.Clear(); hex.ShowBytes(new byte[0], null, Encoding.ASCII);
            info.Text = text;
        }

        public void ShowTrack(string title, FluxStream s, TrackAnalysis a)
        {
            int turns = s.IndexTime.Length - 1, before = revolution.SelectedIndex;
            if (turns < 1 || a.CellUs <= 0) { ShowMessage(title, "This track has no whole revolution to show."); return; }
            Text = name = title; stream = s; analysis = a;
            filling = true;
            revolution.Items.Clear();
            for (int i = 1; i <= turns; i++) revolution.Items.Add("Revolution " + i);
            revolution.SelectedIndex = before >= 0 && before < turns ? before : 0;
            // The choice stays from a track to another, when there is the same one.
            object chosen = view.SelectedItem;
            view.Items.Clear();
            if (a.Own) view.Items.Add(Decoded);
            view.Items.Add(Plain);
            if (!a.Mac && !a.C64) view.Items.Add(Clock);
            view.SelectedIndex = Math.Max(0, chosen == null ? 0 : view.Items.IndexOf(chosen));
            if (a.Own && !wantsPlain && view.SelectedItem.ToString() == Plain) view.SelectedIndex = 0;
            filling = false;
            revolution.Enabled = view.Enabled = save.Enabled = true;
            Fill();
        }

        void Fill()
        {
            if (stream == null || revolution.SelectedIndex < 0) return;
            TrackBytes t = Track = TrackBytes.Read(stream, analysis, revolution.SelectedIndex + 1, Mode);
            Color[] c = new Color[t.Bytes.Length];
            for (int i = 0; i < c.Length; i++) c[i] = Colours[(int)t.Kinds[i]];
            hex.ShowBytes(t.Bytes, t.Changes, Encoding.GetEncoding(28591), c);
            parts.BeginUpdate();
            parts.Items.Clear();
            foreach (TrackPart p in t.Parts)
            {
                string state = p.Changing == 0 ? p.State : p.State + (p.State == "" ? "" : ", ") + p.Changing + " change";
                ListViewItem i = new ListViewItem(new string[] { p.Ms.ToString("0.0", CultureInfo.InvariantCulture), p.Name, p.Count.ToString(), state });
                i.Tag = p;
                if (p.Gap) i.ForeColor = SystemColors.GrayText;
                if (p.Bad) i.ForeColor = Color.Firebrick; else if (p.Changing > 0) i.ForeColor = Color.DarkOrange;
                parts.Items.Add(i);
            }
            parts.EndUpdate();
            info.Text = string.Format(CultureInfo.InvariantCulture, "{0}, cells of {1:0.00} us: {2} bytes{5} from index to index.{3}{4}", t.Coding, analysis.CellUs, t.Bytes.Length,
                t.Changing > 0 ? " " + t.Changing + " bytes of the sectors change from one revolution to another." : "",
                analysis.Sectors.Count > 0 ? "\r\nChoose a part in the list to see it. In the gaps the first bytes after a sector can be out of step."
                : t.Marks ? "\r\nNo known sectors: an own format, or damaged. The bytes are in step with the sync marks 4489."
                : "\r\nNo known sectors and no sync marks: the bytes begin at the index, and can be out of step.",
                Mode == TrackBytes.Show.Decoded ? ", with the sectors decoded," : "");
        }

        TrackBytes.Show Mode { get { string s = view.SelectedItem as string; return s == Decoded ? TrackBytes.Show.Decoded : s == Clock ? TrackBytes.Show.Clock : TrackBytes.Show.Plain; } }

        void GoToPart()
        {
            if (parts.SelectedItems.Count == 0 || hex.VirtualListSize == 0) return;
            TrackPart p = (TrackPart)parts.SelectedItems[0].Tag;
            int row = p.Offset / 16;
            hex.EnsureVisible(hex.VirtualListSize - 1);
            hex.EnsureVisible(Math.Max(0, row - 1));
            hex.SelectedIndices.Clear();
        }

        void Save() { if (Track != null && SaveAs != null) SaveAs(name + (Mode == TrackBytes.Show.Clock ? " with clock" : Mode == TrackBytes.Show.Decoded ? " decoded" : "") + ".bin", Track.Bytes); }
    }
}
