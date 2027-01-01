// Copyright (c) 2026 Giuseppe Papa

using System;
using System.Drawing;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>Asks for the date and the attributes of files. A half checked attribute, which only some of them have, stays as it is.</summary>
    static class PropertiesForm
    {
        public sealed class Change
        {
            public int Mask, Attributes;    // what to change, and its new value
            public DateTime? Time;
        }

        static readonly int[] Bits = { FatVolume.ReadOnly, FatVolume.Hidden, FatVolume.SystemFile, FatVolume.Archive };
        static readonly string[] Names = { "Read only (R)", "Hidden (H)", "System (S)", "Archive (A)" };

        /// <summary>all and any: the attributes that all the files have, and those of at least one. Returns null when the user gives up.</summary>
        public static Change Ask(string title, int all, int any, DateTime? time)
        {
            using (Form d = new Form())
            {
                CheckBox[] boxes = new CheckBox[Bits.Length];
                for (int i = 0; i < boxes.Length; i++)
                {
                    CheckBox b = new CheckBox(); b.Text = Names[i]; b.AutoSize = true; b.Location = new Point(14 + i % 2 * 150, 12 + i / 2 * 26);
                    bool every = (all & Bits[i]) != 0, some = (any & Bits[i]) != 0;
                    b.ThreeState = every != some;
                    b.CheckState = every ? CheckState.Checked : some ? CheckState.Indeterminate : CheckState.Unchecked;
                    boxes[i] = b;
                }
                CheckBox set = new CheckBox(); set.Text = "Change the date"; set.AutoSize = true; set.Location = new Point(14, 76);
                DateTimePicker when = new DateTimePicker(); when.Format = DateTimePickerFormat.Custom; when.CustomFormat = "yyyy-MM-dd HH:mm:ss";
                when.MinDate = new DateTime(1980, 1, 1); when.MaxDate = new DateTime(2107, 12, 31);
                when.Value = time != null && time >= when.MinDate && time <= when.MaxDate ? time.Value : DateTime.Now;
                when.SetBounds(164, 73, 150, 23); when.Enabled = false;
                set.CheckedChanged += delegate { when.Enabled = set.Checked; };
                Button ok = new Button(), cancel = new Button();
                ok.Text = "OK"; ok.DialogResult = DialogResult.OK; ok.SetBounds(148, 112, 80, 26);
                cancel.Text = "Cancel"; cancel.DialogResult = DialogResult.Cancel; cancel.SetBounds(234, 112, 80, 26);
                d.Controls.AddRange(boxes); d.Controls.AddRange(new Control[] { set, when, ok, cancel });
                d.Text = title; d.AcceptButton = ok; d.CancelButton = cancel; d.ClientSize = new Size(326, 150);
                d.FormBorderStyle = FormBorderStyle.FixedDialog; d.MaximizeBox = d.MinimizeBox = d.ShowInTaskbar = false; d.StartPosition = FormStartPosition.CenterParent;
                if (d.ShowDialog(Form.ActiveForm) != DialogResult.OK) return null;
                Change c = new Change();
                for (int i = 0; i < boxes.Length; i++)
                {
                    if (boxes[i].CheckState == CheckState.Indeterminate) continue;
                    int value = boxes[i].Checked ? Bits[i] : 0;
                    if (value == (all & Bits[i]) && value == (any & Bits[i])) continue;
                    c.Mask |= Bits[i]; c.Attributes |= value;
                }
                if (set.Checked) c.Time = when.Value;
                return c;
            }
        }
    }
}
