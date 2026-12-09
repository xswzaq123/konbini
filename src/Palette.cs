using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Konbini
{
    public class PaletteItem
    {
        public string Title, Hint, Group;
        public Action Run;
        public PaletteItem(string group, string title, string hint, Action run) { Group = group; Title = title; Hint = hint; Run = run; }
    }

    /// <summary>Ctrl+K: a small popup to jump to any tool, Settings or action by typing part of its name.</summary>
    public class CommandPalette : ThemedForm
    {
        readonly List<PaletteItem> all;
        readonly TextBox box;
        readonly ListBox list;
        public PaletteItem Chosen;

        public CommandPalette(IEnumerable<PaletteItem> items)
        {
            all = items.ToList();
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            KeyPreview = true; Size = new Size(Theme.Px(480), Theme.Px(380)); BackColor = Theme.Border; Padding = new Padding(1);
            var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card };
            box = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", Theme.Pt(11f)), BackColor = Theme.Input, ForeColor = Theme.Text };
            list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Theme.Px(34), BackColor = Theme.Card, ForeColor = Theme.Text };
            inner.Controls.Add(list); inner.Controls.Add(box);
            Controls.Add(inner);
            Ui.Cue(box, "Type a command or tool name…");
            list.DrawItem += Draw;
            box.TextChanged += delegate { Refill(); };
            list.DoubleClick += delegate { Accept(); };
            list.MouseClick += delegate { Accept(); };
            box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Down) { Step(1); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Up) { Step(-1); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter) { Accept(); e.Handled = e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); e.Handled = e.SuppressKeyPress = true; }
            };
            Deactivate += delegate { if (Visible && Chosen == null) Close(); };
            Shown += delegate { box.Focus(); };
            Refill();
        }

        public TextBox Box { get { return box; } }
        public ListBox Results { get { return list; } }

        void Refill()
        {
            list.BeginUpdate(); list.Items.Clear();
            foreach (var n in Filter(all, box.Text).Take(60)) list.Items.Add(n);
            list.EndUpdate();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void Step(int d) { if (list.Items.Count == 0) return; list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + d)); }

        void Accept() { var s = list.SelectedItem as PaletteItem; if (s == null) return; Chosen = s; DialogResult = DialogResult.OK; Close(); }

        void Draw(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var it = (PaletteItem)list.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Selected : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            var r = new Rectangle(e.Bounds.X + Theme.Space(3), e.Bounds.Y, e.Bounds.Width - Theme.Space(3) * 2, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, it.Title, Theme.Body, r, sel ? Theme.SelectedText : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            string right = it.Hint ?? it.Group;
            if (!string.IsNullOrEmpty(right))
                TextRenderer.DrawText(e.Graphics, right, Theme.Body, r, sel ? Theme.SelectedText : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>Substring matches first (earlier, shorter), then in-order letter matches. Empty query keeps the given order.</summary>
        public static List<PaletteItem> Filter(IEnumerable<PaletteItem> items, string query)
        {
            var q = (query ?? "").Trim().ToLowerInvariant();
            var list = items.ToList();
            if (q.Length == 0) return list;
            var scored = new List<KeyValuePair<int, PaletteItem>>();
            foreach (var n in list)
            {
                var name = n.Title.ToLowerInvariant();
                int i = name.IndexOf(q, StringComparison.Ordinal);
                if (i >= 0) { scored.Add(new KeyValuePair<int, PaletteItem>(i * 100 + name.Length, n)); continue; }
                int p = 0;
                foreach (char c in q) { if (c == ' ') continue; p = name.IndexOf(c, p); if (p < 0) break; p++; }
                if (p >= 0) scored.Add(new KeyValuePair<int, PaletteItem>(100000 + name.Length, n));
            }
            return scored.OrderBy(k => k.Key).Select(k => k.Value).ToList();
        }
    }
}
