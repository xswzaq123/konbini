using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>The properties pane of a selected building block. Its controls are generated from the block type's schema.
    /// An edit calls <see cref="Changed"/> with the new data and an undo key (typing in one field groups into one undo step).</summary>
    public class BlockPane : Panel
    {
        public event Action<BlockData, string> Changed;
        public event Action Duplicate, Delete, SaveAsMine, Closed;
        /// <summary>Copies a picked image file into the vault and returns its vault-relative path, or null.</summary>
        public Func<string, string> ImportImage;
        public Func<Color?, Color?> PickColour;

        readonly FlowLayoutPanel body;
        readonly Label title;
        BlockData data; string shownJson;
        bool building;

        public BlockPane()
        {
            Width = 310; Dock = DockStyle.Right; Padding = new Padding(10, 6, 6, 6); Visible = false; Tag = "pane";
            title = new Label { Dock = DockStyle.Top, Height = 28, Font = Theme.Bold, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, 6, 0, 0) };
            AddBtn(bar, "Duplicate", delegate { var h = Duplicate; if (h != null) h(); });
            AddBtn(bar, "Save as my block", delegate { var h = SaveAsMine; if (h != null) h(); });
            AddBtn(bar, "Delete", delegate { var h = Delete; if (h != null) h(); }, true);
            body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
            Controls.Add(body); Controls.Add(bar); Controls.Add(title);
            Resize += delegate { FitRows(); };
        }

        static void AddBtn(FlowLayoutPanel f, string t, Action a, bool danger = false)
        {
            var b = Theme.SecondaryButton(t); if (danger) Theme.MarkDanger(b); b.AutoSize = true; b.Margin = new Padding(0, 0, 4, 4);
            b.Click += delegate { a(); };
            f.Controls.Add(b);
        }

        public BlockData Data { get { return data; } }

        /// <summary>Shows a block (null hides the pane). Rebuilds the fields only when the data differs from what's already shown.</summary>
        public void Sync(BlockData d)
        {
            if (d == null || d.T == null) { Visible = false; data = null; shownJson = null; return; }
            string j = d.ToJson();
            if (Visible && j == shownJson) return;
            data = d.Clone(); shownJson = j; Visible = true;
            Rebuild();
        }

        void Rebuild()
        {
            building = true; builtW = RowW;
            body.SuspendLayout();
            var old = body.Controls.Cast<Control>().ToList();
            body.Controls.Clear();
            foreach (var c in old) c.Dispose();
            title.Text = data.T.Name;
            foreach (var p in data.T.Props) AddField(body, p, () => data.P[p.Key], v => data.P[p.Key] = v, p.Key, RowW);
            body.ResumeLayout();
            building = false;
            Theme.Apply(body);
            FitRows();
        }

        int builtW;
        int RowW { get { return Math.Max(150, body.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 6); } }

        void FitRows() { if (data != null && Visible && !building && Math.Abs(RowW - builtW) > 4) Rebuild(); }

        void Fire(string key)
        {
            if (building) return;
            shownJson = data.ToJson();
            var h = Changed; if (h != null) h(data.Clone(), key);
        }

        // ---------- one field ----------

        void AddField(FlowLayoutPanel parent, PropDef p, Func<object> get, Action<object> set, string key, int w)
        {
            var row = new Panel { Height = 52, Width = w, Margin = new Padding(0, 0, 0, 6) };
            var lbl = Theme.MutedLabel(p.Label); lbl.Dock = DockStyle.Top; lbl.AutoSize = false; lbl.Height = 18;
            row.Controls.Add(lbl);
            switch (p.Kind)
            {
                case PropKind.Text:
                case PropKind.Multiline:
                    {
                        bool multi = p.Kind == PropKind.Multiline;
                        var tb = new TextBox { Dock = DockStyle.Fill, Text = (string)get(), Multiline = multi, AcceptsReturn = multi, ScrollBars = multi ? ScrollBars.Vertical : ScrollBars.None };
                        if (multi) row.Height = 100;
                        tb.TextChanged += delegate { if (building) return; set(multi ? tb.Text.Replace("\r\n", "\n") : tb.Text); Fire("t:" + key); };
                        row.Controls.Add(multi ? (Control)tb : Ui.Frame(tb)); row.Controls[row.Controls.Count - 1].BringToFront();
                        break;
                    }
                case PropKind.Colour:
                    {
                        row.Height = 22 + 30 * ((11 * 30 + w - 1) / Math.Max(60, w) + 1);
                        var fl = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
                        Action<string> pick = delegate(string hex) { set(hex); Fire(null); Rebuild2(); };
                        fl.Controls.Add(Chip(null, "Auto", (string)get() == "", delegate { pick(""); }));
                        foreach (var hx in Pal.Swatches)
                        {
                            var hex2 = hx;
                            fl.Controls.Add(Chip(Pal.Parse(hx, Color.Gray), null, string.Equals((string)get(), hx, StringComparison.OrdinalIgnoreCase), delegate { pick(hex2); }));
                        }
                        fl.Controls.Add(Chip(null, "Other…", false, delegate
                        {
                            var c = PickColour == null ? null : PickColour(Pal.IsHex((string)get()) ? (Color?)Pal.Parse((string)get(), Color.Gray) : null);
                            if (c.HasValue) pick(Pal.Hex(c.Value));
                        }));
                        row.Controls.Add(fl); fl.BringToFront();
                        break;
                    }
                case PropKind.Choice:
                    {
                        var cb = new FlatCombo { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
                        cb.Items.AddRange(p.Choices);
                        cb.SelectedItem = (string)get();
                        cb.SelectedIndexChanged += delegate { if (building || cb.SelectedItem == null) return; set((string)cb.SelectedItem); Fire(null); };
                        row.Controls.Add(cb); cb.BringToFront(); row.Height = 54;
                        break;
                    }
                case PropKind.Number:
                    {
                        var nb = new NumBox { Minimum = p.Min, Maximum = p.Max, Value = (int)get(), Width = 90, Dock = DockStyle.Left };
                        nb.ValueChanged += delegate { if (building) return; set((int)nb.Value); Fire("n:" + key); };
                        row.Controls.Add(nb); nb.BringToFront();
                        break;
                    }
                case PropKind.Bool:
                    {
                        row.Controls.Remove(lbl); lbl.Dispose(); row.Height = 26;
                        var ck = new CheckBox { Text = p.Label, Dock = DockStyle.Fill, Checked = (bool)get(), CheckAlign = ContentAlignment.MiddleLeft };
                        ck.CheckedChanged += delegate { if (building) return; set(ck.Checked); Fire(null); };
                        row.Controls.Add(ck);
                        break;
                    }
                case PropKind.Image:
                    {
                        row.Height = 58;
                        var fl = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true };
                        var cur = (string)get();
                        var name = Theme.MutedLabel(cur == "" ? "No image" : cur); name.AutoSize = true; name.Margin = new Padding(0, 6, 8, 0);
                        fl.Controls.Add(name);
                        AddBtn(fl, cur == "" ? "Choose image…" : "Change…", delegate
                        {
                            using (var d = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.svg|All files|*.*", Title = "Choose an image" })
                            {
                                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                                var rel = ImportImage == null ? null : ImportImage(d.FileName);
                                if (rel == null) return;
                                set(rel); Fire(null); Rebuild2();
                            }
                        });
                        if (cur != "") AddBtn(fl, "Remove", delegate { set(""); Fire(null); Rebuild2(); }, true);
                        row.Controls.Add(fl); fl.BringToFront();
                        break;
                    }
                case PropKind.List:
                    AddList(parent, row, lbl, p, get, set, w);
                    return;
            }
            parent.Controls.Add(row);
        }

        // Rebuild after the controls' data changed from inside a handler (colour chips, image, list edits).
        void Rebuild2() { BeginInvoke((Action)delegate { if (data != null && !IsDisposed) Rebuild(); }); }

        static Control Chip(Color? c, string text, bool on, Action click)
        {
            var b = new SwatchChip { Fill = c, Caption = text, On = on, Margin = new Padding(0, 2, 4, 2), Cursor = Cursors.Hand, TabStop = false };
            b.Click += delegate { click(); };
            return b;
        }
        // ---------- a list of items ----------

        void AddList(FlowLayoutPanel parent, Panel row, Label lbl, PropDef p, Func<object> get, Action<object> set, int w)
        {
            var items = (List<Dictionary<string, object>>)get();
            var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Width = w, Margin = new Padding(0, 0, 0, 6) };
            lbl.Dock = DockStyle.None; lbl.Font = Theme.Bold; lbl.AutoSize = true; lbl.Text = p.Label + " (" + items.Count + ")";
            box.Controls.Add(lbl);
            for (int i = 0; i < items.Count; i++)
            {
                int idx = i; var item = items[i];
                var card = new FlowLayoutPanel { Tag = "item", Padding = new Padding(6), FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0, 2, 0, 4), AutoSize = true, BorderStyle = BorderStyle.FixedSingle };
                var hdr = new FlowLayoutPanel { Width = w - 16, Height = 32, WrapContents = false };
                var hl = Theme.MutedLabel(char.ToUpper(p.ItemName[0]) + p.ItemName.Substring(1) + " " + (i + 1)); hl.AutoSize = true; hl.Margin = new Padding(0, 6, 8, 0);
                hdr.Controls.Add(hl);
                Action<string, Action, bool> ib = delegate(string t, Action a, bool en)
                {
                    var b = Theme.SecondaryButton(t); if (t == "✕") Theme.MarkDanger(b); b.AutoSize = false; b.Width = 30; b.Height = 26; b.Margin = new Padding(0, 0, 3, 0); b.Padding = Padding.Empty; b.Enabled = en;
                    b.Click += delegate { a(); }; hdr.Controls.Add(b);
                };
                ib("▲", delegate { Swap(items, idx, idx - 1); Fire(null); Rebuild2(); }, idx > 0);
                ib("▼", delegate { Swap(items, idx, idx + 1); Fire(null); Rebuild2(); }, idx < items.Count - 1);
                ib("✕", delegate { items.RemoveAt(idx); Fire(null); Rebuild2(); }, items.Count > p.MinItems);
                var inner = new FlowLayoutPanel { Width = w - 16, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
                foreach (var f in p.Item)
                {
                    var fd = f;
                    AddField(inner, fd, () => item[fd.Key], v => item[fd.Key] = v, p.Key + idx + fd.Key, w - 30);
                }
                card.Controls.Add(hdr); card.Controls.Add(inner);
                box.Controls.Add(card);
            }
            var add = Theme.SecondaryButton("+ Add " + p.ItemName); add.AutoSize = true;
            add.Enabled = items.Count < p.MaxItems;
            add.Click += delegate
            {
                var n = p.Item.ToDictionary(f => f.Key, f => PropDef.Default(f));
                if (items.Count > 0) foreach (var kv in items[items.Count - 1]) if (kv.Value is string && p.Item.First(f => f.Key == kv.Key).Kind == PropKind.Colour) n[kv.Key] = kv.Value;
                items.Add(n); Fire(null); Rebuild2();
            };
            box.Controls.Add(add);
            parent.Controls.Add(box);
            row.Dispose();
        }

        static void Swap(List<Dictionary<string, object>> l, int a, int b)
        {
            if (a < 0 || b < 0 || a >= l.Count || b >= l.Count) return;
            var t = l[a]; l[a] = l[b]; l[b] = t;
        }
    }

    /// <summary>A colour swatch or small text button that paints itself, so the theme can't recolour it.</summary>
    class SwatchChip : Control
    {
        public Color? Fill; public string Caption; public bool On;
        public SwatchChip() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true); Height = 26; Width = 26; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            using (var path = Theme.RoundRect(r, 5))
            {
                using (var br = new SolidBrush(Fill ?? Theme.Input)) g.FillPath(br, path);
                using (var p = new Pen(On ? Theme.Accent : Theme.Border, On ? 3 : 1)) g.DrawPath(p, path);
            }
            if (Caption != null) TextRenderer.DrawText(g, Caption, Theme.Body, ClientRectangle, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
        public override Size GetPreferredSize(Size proposed) { return Caption == null ? new Size(26, 26) : new Size(TextRenderer.MeasureText(Caption, Theme.Body).Width + 16, 26); }
        protected override void OnCreateControl() { base.OnCreateControl(); if (Caption != null) Width = GetPreferredSize(Size.Empty).Width; }
    }
}