using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>The label picker in the card dialog: nine colour dots and "none". Paints its own colours (Theme.Apply would reset BackColor).</summary>
    public class LabelSwatches : Control
    {
        public string Value = "";
        public event EventHandler ValueChanged;
        const int D = 22, Gap = 8;

        public LabelSwatches() { SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true); Height = D + 8; Width = (D + Gap) * (KanbanModel.Labels.Length + 1); Cursor = Cursors.Hand; TabStop = true; }

        Rectangle Slot(int i) { return new Rectangle(2 + i * (D + Gap), 4, D, D); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            for (int i = 0; i <= KanbanModel.Labels.Length; i++)
            {
                var r = Slot(i);
                bool none = i == 0;
                string name = none ? "" : KanbanModel.Labels[i - 1];
                bool sel = Value == name;
                if (none) using (var p = new Pen(Theme.Muted)) { g.DrawEllipse(p, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3); g.DrawLine(p, r.X + 5, r.Bottom - 5, r.Right - 5, r.Y + 5); }
                else using (var b = new SolidBrush(KanbanModel.LabelColours[i - 1])) g.FillEllipse(b, r.X + 1, r.Y + 1, r.Width - 3, r.Height - 3);
                if (sel) using (var p = new Pen(Theme.Text, 2f)) g.DrawEllipse(p, r.X - 2, r.Y - 2, r.Width + 3, r.Height + 3);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            for (int i = 0; i <= KanbanModel.Labels.Length; i++)
                if (Slot(i).Contains(e.Location)) { Value = i == 0 ? "" : KanbanModel.Labels[i - 1]; Invalidate(); var h = ValueChanged; if (h != null) h(this, EventArgs.Empty); return; }
        }
    }

    /// <summary>Edit one card: title, notes, label, due date (yyyy-mm-dd), checklist, done, or delete it.</summary>
    public class KanbanCardDialog : ThemedForm
    {
        /// <summary>The edited copy (valid after OK).</summary>
        public KCard Result;
        public bool Deleted;
        /// <summary>Test switch for the delete confirmation.</summary>
        public static Func<IWin32Window, string, bool> Confirm;

        readonly TextBox title, notes, due, newItem;
        readonly LabelSwatches swatches;
        readonly Label dueMsg;
        readonly CheckBox done;
        readonly TableLayoutPanel checkTable;
        readonly Panel checkHost;
        readonly List<KCheck> items;

        public KanbanCardDialog(KCard card, string columnName)
        {
            Text = "Card in " + columnName;
            FormBorderStyle = FormBorderStyle.FixedDialog; MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; Font = Theme.Body; Padding = new Padding(14);
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            items = new List<KCheck>(); foreach (var i in card.Items) items.Add(i.Clone());

            const int W = 440;
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
            Func<string, Label> lab = t => new Label { Text = t, AutoSize = true, Tag = "muted", Margin = new Padding(0, 8, 0, 3) };

            flow.Controls.Add(lab("Title"));
            title = new TextBox { Text = card.Title, Width = W };
            flow.Controls.Add(title);

            flow.Controls.Add(lab("Notes"));
            notes = new TextBox { Text = card.Notes.Replace("\n", "\r\n"), Width = W, Height = 80, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical };
            flow.Controls.Add(notes);

            flow.Controls.Add(lab("Label"));
            swatches = new LabelSwatches { Value = card.Label };
            flow.Controls.Add(swatches);

            flow.Controls.Add(lab("Due date (yyyy-mm-dd)"));
            var dueRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            due = new TextBox { Text = card.Due, Width = 110, MaxLength = 10 };
            var clear = Theme.SecondaryButton("Clear"); clear.AutoSize = true;
            clear.Click += delegate { due.Text = ""; dueMsg.Text = ""; };
            dueMsg = new Label { AutoSize = true, ForeColor = Color.FromArgb(220, 38, 38), Margin = new Padding(8, 6, 0, 0) };
            dueRow.Controls.Add(due); dueRow.Controls.Add(clear); dueRow.Controls.Add(dueMsg);
            flow.Controls.Add(dueRow);

            flow.Controls.Add(lab("Checklist"));
            checkTable = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = new Padding(0) };
            checkTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 26)); checkTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); checkTable.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 30));
            checkHost = new Panel { Width = W, Height = 28, AutoScroll = true, Margin = new Padding(0) };
            checkHost.Controls.Add(checkTable);
            flow.Controls.Add(checkHost);
            var addRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 4, 0, 0) };
            newItem = new TextBox { Width = W - 72 };
            var add = Theme.SecondaryButton("Add"); add.AutoSize = true;
            Action addItem = () => { var t = newItem.Text.Trim(); if (t.Length == 0) return; items.Add(new KCheck { Text = t }); newItem.Text = ""; RebuildChecks(); newItem.Focus(); };
            add.Click += delegate { addItem(); };
            newItem.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; addItem(); } };
            Ui.Cue(newItem, "Add a checklist item");
            addRow.Controls.Add(newItem); addRow.Controls.Add(add);
            flow.Controls.Add(addRow);

            done = new CheckBox { Text = "Done", Checked = card.Done, AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
            flow.Controls.Add(done);

            var buttons = new TableLayoutPanel { Width = W, Height = 40, ColumnCount = 3, Margin = new Padding(0, 10, 0, 0) };
            buttons.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); buttons.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var del = Theme.MarkDanger(Theme.SecondaryButton("Delete card")); del.AutoSize = true; del.Anchor = AnchorStyles.Left;
            var ok = Theme.PrimaryButton("Save"); ok.AutoSize = true;
            var cancel = Theme.SecondaryButton("Cancel"); cancel.AutoSize = true; cancel.DialogResult = DialogResult.Cancel;
            buttons.Controls.Add(del, 0, 0); buttons.Controls.Add(ok, 1, 0); buttons.Controls.Add(cancel, 2, 0);
            flow.Controls.Add(buttons);
            Controls.Add(flow);
            AcceptButton = null; CancelButton = cancel;

            del.Click += delegate
            {
                bool yes = Confirm != null ? Confirm(this, "Delete this card?") : Theme.Message(this, "Delete this card?", "Delete card", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
                if (yes) { Deleted = true; DialogResult = DialogResult.OK; Close(); }
            };
            ok.Click += delegate { if (Commit(card)) { DialogResult = DialogResult.OK; Close(); } };
            RebuildChecks();
            Ui.FrameBoxes(this);
            Theme.Apply(this);
            BackColor = Theme.Bg;
            dueMsg.ForeColor = Color.FromArgb(220, 38, 38);
            Shown += delegate { title.SelectAll(); title.Focus(); };
        }

        /// <summary>True if the text is empty or a real yyyy-mm-dd date.</summary>
        public static bool ValidDue(string s)
        {
            DateTime d;
            return s.Length == 0 || (s.Length == 10 && DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d));
        }

        bool Commit(KCard original)
        {
            string d = due.Text.Trim();
            if (!ValidDue(d)) { dueMsg.Text = "Use yyyy-mm-dd, e.g. 2026-12-20"; due.Focus(); return false; }
            var c = original.Clone();
            c.Title = title.Text.Replace("\r", "").Replace("\n", " ").Trim();
            c.Notes = notes.Text.Replace("\r\n", "\n").Replace("\r", "\n").TrimEnd('\n', ' ');
            c.Label = swatches.Value; c.Due = d; c.Done = done.Checked;
            c.Items = items.FindAll(i => i.Text.Trim().Length > 0);
            Result = c;
            return true;
        }

        void RebuildChecks()
        {
            checkTable.SuspendLayout();
            foreach (Control c in new List<Control>(checkTable.Controls.Cast<Control>())) { checkTable.Controls.Remove(c); c.Dispose(); }
            checkTable.RowStyles.Clear(); checkTable.RowCount = items.Count;
            for (int r = 0; r < items.Count; r++)
            {
                var it = items[r];
                checkTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var cb = new CheckBox { Checked = it.Done, AutoSize = false, Width = 22, Height = 24, Margin = new Padding(0, 2, 0, 2) };
                cb.CheckedChanged += delegate { it.Done = cb.Checked; };
                var tb = new TextBox { Text = it.Text, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 4, 2) };
                tb.TextChanged += delegate { it.Text = tb.Text; };
                var rm = Theme.SecondaryButton("×"); rm.Width = 26; rm.Height = 24; rm.AutoSize = false; rm.Padding = Padding.Empty; rm.Margin = new Padding(0, 2, 0, 2);
                rm.Click += delegate { items.Remove(it); RebuildChecks(); };
                checkTable.Controls.Add(cb, 0, r); checkTable.Controls.Add(tb, 1, r); checkTable.Controls.Add(rm, 2, r);
            }
            checkTable.ResumeLayout();
            checkHost.Height = Math.Max(28, Math.Min(140, items.Count * 30 + 4));
            Theme.Apply(checkTable);
        }
    }
}
