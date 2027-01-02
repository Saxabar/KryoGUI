// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Drawing;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>The protection report: what it means above, and a table with the tracks and what was found on them.</summary>
    public sealed class ReportViewer : Form
    {
        static readonly Color NameColor = Color.FromArgb(255, 244, 204), LineColor = Color.FromArgb(225, 225, 225);

        internal readonly Label headline = new Label(), advice = new Label();
        internal readonly DataGridView table = new DataGridView();
        readonly TableLayoutPanel top = new TableLayoutPanel();

        public ReportViewer(ProtectionReport r, string source)
        {
            Text = "Protections - " + source;
            ClientSize = new Size(760, 420); MinimumSize = new Size(460, 260);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; KeyPreview = true;

            PictureBox sign = new PictureBox(); sign.Size = new Size(32, 32); sign.Margin = new Padding(0, 2, 12, 0);
            sign.Image = (r.Signs + r.Doubts > 0 ? SystemIcons.Warning : SystemIcons.Information).ToBitmap();
            headline.Text = r.Headline; advice.Text = r.Advice;
            headline.AutoSize = advice.AutoSize = true; headline.UseMnemonic = advice.UseMnemonic = false;
            headline.Margin = new Padding(0, 0, 0, 4); advice.Margin = new Padding(0);
            top.Dock = DockStyle.Top; top.AutoSize = true; top.Padding = new Padding(14, 12, 14, 12); top.ColumnCount = 2; top.RowCount = 2;
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.Controls.Add(sign, 0, 0); top.SetRowSpan(sign, 2); top.Controls.Add(headline, 1, 0); top.Controls.Add(advice, 1, 1);

            table.Dock = DockStyle.Fill; table.ReadOnly = true; table.RowHeadersVisible = false; table.MultiSelect = true;
            table.AllowUserToAddRows = table.AllowUserToDeleteRows = table.AllowUserToResizeRows = false;
            table.SelectionMode = DataGridViewSelectionMode.FullRowSelect; table.BackgroundColor = SystemColors.Window; table.BorderStyle = BorderStyle.None;
            table.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal; table.GridColor = LineColor;
            table.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            table.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
            table.DefaultCellStyle.WrapMode = DataGridViewTriState.True; table.DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
            table.DefaultCellStyle.Alignment = DataGridViewContentAlignment.TopLeft;
            table.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
            table.ClipboardCopyMode = DataGridViewClipboardCopyMode.EnableWithoutHeaderText;
            table.Columns.Add("where", "Tracks"); table.Columns.Add("what", "What was found");
            table.Columns[0].Width = 200;
            table.Columns[1].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            foreach (DataGridViewColumn c in table.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            foreach (ProtectionReport.Finding f in r.Findings)
            {
                // The sides one under the other, and every text with its capital letter.
                int i = table.Rows.Add(f.Where.Replace("; ", "\r\n"), char.ToUpperInvariant(f.What[0]) + f.What.Substring(1));
                if (f.Named) table.Rows[i].DefaultCellStyle.BackColor = NameColor;
            }

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Bottom; bottom.AutoSize = true; bottom.FlowDirection = FlowDirection.RightToLeft; bottom.Padding = new Padding(8, 6, 8, 6);
            Button close = new Button(); close.Text = "Close"; close.AutoSize = true; close.Padding = new Padding(6, 1, 6, 1); close.Click += delegate { Close(); };
            bottom.Controls.Add(close);
            Controls.Add(table); Controls.Add(top); Controls.Add(bottom);
            ActiveControl = close;
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            headline.Font = new Font(Font.FontFamily, Font.Size * 1.3f, FontStyle.Bold);
            foreach (DataGridViewRow w in table.Rows) if (w.DefaultCellStyle.BackColor == NameColor) w.DefaultCellStyle.Font = new Font(Font, FontStyle.Bold);
            FitText();
            table.ClearSelection();
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); FitText(); }

        /// <summary>A label goes to a new line only when it has a width.</summary>
        void FitText()
        {
            int width = Math.Max(100, ClientSize.Width - 80);
            headline.MaximumSize = advice.MaximumSize = new Size(width, 0);
        }
    }
}
