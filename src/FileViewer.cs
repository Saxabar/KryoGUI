// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>Shows a file of a disk as text or in hexadecimal, without extracting it.</summary>
    public sealed class FileViewer : Form
    {
        readonly byte[] data, text;
        internal readonly ComboBox view = new ComboBox(), encoding = new ComboBox();
        internal readonly TextBox textBox = new TextBox();
        internal readonly HexView hexList;
        internal static readonly int[] CodePages = { 437, 850, 28591, 1252, 10000, 932, 65001 };
        internal static readonly string[] CodeNames = { "DOS (437)", "DOS Western Europe (850)", "Latin 1 (Amiga, Acorn)", "Windows (1252)", "Macintosh", "Japanese (932)", "UTF-8" };

        /// <summary>textPart is the part shown as text: it differs from data for Macintosh files with a resource fork.</summary>
        public FileViewer(string name, byte[] data, byte[] textPart, int codePage, string problem, bool hex, Font mono)
        {
            this.data = data; text = textPart;
            Text = name; ClientSize = new Size(760, 540); MinimumSize = new Size(420, 260);
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false; KeyPreview = true;

            FlowLayoutPanel bar = new FlowLayoutPanel();
            bar.Dock = DockStyle.Top; bar.AutoSize = true; bar.WrapContents = false; bar.Padding = new Padding(4);
            view.DropDownStyle = encoding.DropDownStyle = ComboBoxStyle.DropDownList;
            view.Items.AddRange(new object[] { "Text", "Hexadecimal" }); view.Width = 110;
            encoding.Items.AddRange(CodeNames); encoding.Width = 180;
            encoding.SelectedIndex = Math.Max(0, Array.IndexOf(CodePages, codePage));
            Label info = new Label(); info.AutoSize = true; info.Margin = new Padding(8, 7, 3, 0);
            info.Text = data.Length.ToString("N0") + " bytes" + (problem != "" ? " - DAMAGED: " + problem : "");
            if (problem != "") info.ForeColor = Color.Firebrick;
            bar.Controls.AddRange(new Control[] { view, encoding, info });

            textBox.Multiline = textBox.ReadOnly = true; textBox.WordWrap = false; textBox.ScrollBars = ScrollBars.Both;
            textBox.Dock = DockStyle.Fill; textBox.Font = mono; textBox.BackColor = SystemColors.Window;
            hexList = new HexView(mono);

            Controls.Add(textBox); Controls.Add(hexList); Controls.Add(bar);
            view.SelectedIndexChanged += delegate { ShowContent(); };
            encoding.SelectedIndexChanged += delegate { ShowContent(); };
            KeyDown += delegate(object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Close(); };
            view.SelectedIndex = hex ? 1 : 0;
        }

        internal static Encoding CodingAt(int index) { return Encoding.GetEncoding(CodePages[index]); }

        Encoding Coding { get { return CodingAt(encoding.SelectedIndex); } }

        void ShowContent()
        {
            bool hex = view.SelectedIndex == 1;
            if (hex) hexList.ShowBytes(data, null, Coding);
            else { textBox.Text = ToText(text, Coding); textBox.Select(0, 0); }
            hexList.Visible = hex; textBox.Visible = !hex;
        }

        /// <summary>Text with the line ends of Windows. Other control characters become dots: a zero would end the text.</summary>
        public static string ToText(byte[] b, Encoding coding)
        {
            string s = coding.GetString(b);
            StringBuilder r = new StringBuilder(s.Length + s.Length / 30);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < s.Length && s[i + 1] == '\n') i++;
                    r.Append("\r\n");
                }
                else r.Append(c == '\t' || !char.IsControl(c) ? c : '.');
            }
            return r.ToString();
        }
    }
}
