using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>Ctrl+O: a small borderless popup to jump to a note by (fuzzy) name.</summary>
    public class QuickSwitcher : ThemedForm
    {
        readonly List<string> all;
        readonly TextBox box;
        readonly ListBox list;
        public string Chosen;

        public QuickSwitcher(IEnumerable<string> notes)
        {
            all = notes.ToList();
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            KeyPreview = true; Size = new Size(Theme.Px(420), Theme.Px(330)); BackColor = Theme.Border; Padding = new Padding(1);
            var inner = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card };
            box = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", Theme.Pt(11f)), BackColor = Theme.Input, ForeColor = Theme.Text };
            list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Theme.Px(34), BackColor = Theme.Card, ForeColor = Theme.Text };
            inner.Controls.Add(list); inner.Controls.Add(box);
            Controls.Add(inner);
            Ui.Cue(box, "Go to note…");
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
            foreach (var n in Filter(all, box.Text).Take(50)) list.Items.Add(n);
            list.EndUpdate();
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void Step(int d) { if (list.Items.Count == 0) return; list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, list.SelectedIndex + d)); }

        void Accept() { var s = list.SelectedItem as string; if (s == null) return; Chosen = s; DialogResult = DialogResult.OK; Close(); }

        void Draw(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var rel = (string)list.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Selected : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            var name = Path.GetFileNameWithoutExtension(rel);
            var dir = Path.GetDirectoryName(rel);
            var r = new Rectangle(e.Bounds.X + Theme.Space(3), e.Bounds.Y, e.Bounds.Width - Theme.Space(3) * 2, e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, name, Font, r, sel ? Theme.SelectedText : Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (!string.IsNullOrEmpty(dir))
                TextRenderer.DrawText(e.Graphics, dir, Font, r, sel ? Theme.SelectedText : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        /// <summary>Substring matches first (earlier position, shorter name), then in-order letter matches.</summary>
        public static List<string> Filter(IEnumerable<string> notes, string query)
        {
            var q = (query ?? "").Trim().ToLowerInvariant();
            var list = notes.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (q.Length == 0) return list;
            var scored = new List<KeyValuePair<int, string>>();
            foreach (var n in list)
            {
                var name = Path.GetFileNameWithoutExtension(n).ToLowerInvariant();
                int i = name.IndexOf(q, StringComparison.Ordinal);
                if (i >= 0) { scored.Add(new KeyValuePair<int, string>(i * 100 + name.Length, n)); continue; }
                int p = 0;
                foreach (char c in q) { if (c == ' ') continue; p = name.IndexOf(c, p); if (p < 0) break; p++; }
                if (p >= 0) scored.Add(new KeyValuePair<int, string>(100000 + name.Length, n));
            }
            return scored.OrderBy(k => k.Key).Select(k => k.Value).ToList();
        }
    }
}
