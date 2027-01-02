using System;
using System.Windows.Forms;

namespace KryoFluxGui
{
    /// <summary>An editable list. Windows selects its text by itself when the size, the text or the state changes:
    /// here the text is selected only by the user.</summary>
    class EditBox : ComboBox
    {
        public EditBox() { DropDownStyle = ComboBoxStyle.DropDown; }

        void Deselect()
        {
            if (IsHandleCreated && DropDownStyle == ComboBoxStyle.DropDown && SelectionLength > 0) Select(Text.Length, 0);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            BeginInvoke(new MethodInvoker(Deselect));
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Deselect();
            if (IsHandleCreated) BeginInvoke(new MethodInvoker(Deselect)); // in a nested table the text is selected after this event
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); if (!Focused) Deselect(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Deselect(); }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); Deselect(); }

        protected override void OnSelectionChangeCommitted(EventArgs e)
        {
            base.OnSelectionChangeCommitted(e);
            if (IsHandleCreated) BeginInvoke(new MethodInvoker(Deselect)); // the text is selected after this event
        }
    }
}
