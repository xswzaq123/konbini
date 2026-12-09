using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Konbini
{
    /// <summary>Window chrome, size tokens, themed message box, tooltip and frame helpers (the rest of Theme is in Theme.cs).</summary>
    public static partial class Theme
    {
        // ---------------- size tokens (all scaled by Settings.TextScale; Windows scales the app for DPI) ----------------

        static readonly int[] spaceSteps = { 0, 4, 8, 12, 16, 24, 32 };
        /// <summary>The spacing grid: Space(1..6) = 4, 8, 12, 16, 24, 32 px.</summary>
        public static int Space(int step) { return Px(spaceSteps[Math.Max(0, Math.Min(6, step))]); }
        /// <summary>Height of buttons, inputs and drop-downs.</summary>
        public static int ControlHeight { get { return Px(32); } }
        /// <summary>Height of compact controls (toolbars, dense rows).</summary>
        public static int CompactHeight { get { return Px(28); } }
        public static int RadiusControl { get { return Px(6); } }
        public static int RadiusPopup { get { return Px(8); } }
        public static int RadiusCard { get { return Px(10); } }

        /// <summary>Type ramp: Small (captions, card headings), Body, Bold, Heading (section titles), Title (page titles).</summary>
        public static readonly Font Heading = new Font("Segoe UI Semibold", Pt(12f));

        // ---------------- window chrome ----------------

        [DllImport("user32.dll")]
        static extern bool GetComboBoxInfo(IntPtr hwnd, ref COMBOBOXINFO info);
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential)]
        struct COMBOBOXINFO { public int cbSize; public RECT rcItem, rcButton; public int state; public IntPtr hwndCombo, hwndItem, hwndList; }

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, object> windowHooked = new System.Runtime.CompilerServices.ConditionalWeakTable<Form, object>();
        static bool sweepHooked;

        /// <summary>Gives a window the app's chrome: dark/light caption, caption, text and border colours from the theme, and
        /// Windows 11 rounded corners. Re-applied whenever the handle is created and when the theme changes. Silently ignored on
        /// older Windows.</summary>
        public static void Window(Form f)
        {
            if (!sweepHooked) { sweepHooked = true; Settings.Changed += delegate { SweepWindows(); }; }
            object seen;
            if (!windowHooked.TryGetValue(f, out seen))
            {
                windowHooked.Add(f, null);
                f.HandleCreated += delegate { Chrome(f); };
            }
            if (f.IsHandleCreated) Chrome(f);
        }

        static void SweepWindows()
        {
            foreach (Form f in Application.OpenForms.Cast<Form>().ToList())
            {
                var form = f;
                if (form.IsDisposed) continue;
                try
                {
                    if (form.InvokeRequired) form.BeginInvoke((Action)(() => Window(form)));
                    else Window(form);
                }
                catch (InvalidOperationException) { }
            }
        }

        static void Chrome(Form f)
        {
            try
            {
                IntPtr h = f.Handle;
                int dark = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(h, 20, ref dark, 4) != 0) DwmSetWindowAttribute(h, 19, ref dark, 4);
                int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4);
                int border = ColorTranslator.ToWin32(Border); DwmSetWindowAttribute(h, 34, ref border, 4);
                int caption = ColorTranslator.ToWin32(Bg); DwmSetWindowAttribute(h, 35, ref caption, 4);
                int text = ColorTranslator.ToWin32(Text); DwmSetWindowAttribute(h, 36, ref text, 4);
            }
            catch { }
        }

        /// <summary>Rounded corners for a popup window (menu, combo list) by handle.</summary>
        internal static void RoundWindow(IntPtr h)
        {
            try { int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4); } catch { }
        }

        /// <summary>Rounds the open list of a drop-down.</summary>
        internal static void RoundComboList(ComboBox c)
        {
            try
            {
                var info = new COMBOBOXINFO(); info.cbSize = Marshal.SizeOf(typeof(COMBOBOXINFO));
                if (GetComboBoxInfo(c.Handle, ref info) && info.hwndList != IntPtr.Zero) RoundWindow(info.hwndList);
            }
            catch { }
        }

        // ---------------- themed ToolTip ----------------

        /// <summary>A tooltip in theme colours (the system one is always light). Use instead of Theme.Tip().</summary>
        public static ToolTip Tip()
        {
            var t = new ToolTip { OwnerDraw = true, InitialDelay = 400, ReshowDelay = 100, AutoPopDelay = 12000 };
            t.Popup += (s, e) =>
            {
                string text = e.AssociatedControl == null ? "" : t.GetToolTip(e.AssociatedControl);
                var sz = TextRenderer.MeasureText(text, Body, new Size(Px(340), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                e.ToolTipSize = new Size(sz.Width + Space(3) * 2, sz.Height + Space(2) * 2 - 2);
            };
            t.Draw += (s, e) =>
            {
                var g = e.Graphics;
                using (var b = new SolidBrush(Card)) g.FillRectangle(b, e.Bounds);
                using (var p = new Pen(Border)) g.DrawRectangle(p, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                TextRenderer.DrawText(g, e.ToolTipText, Body, Rectangle.Inflate(e.Bounds, -Space(3), -Space(1)), Text, Card,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
            };
            return t;
        }

        // ---------------- themed message box ----------------

        /// <summary>Test hook: when set and it returns a value, Message returns that without showing anything.</summary>
        public static Func<string, string, MessageBoxButtons, DialogResult?> MessageAnswer;

        public static DialogResult Message(IWin32Window owner, string text, string caption,
            MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None, MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            if (MessageAnswer != null) { var a = MessageAnswer(text, caption, buttons); if (a.HasValue) return a.Value; }
            var ctl = owner as Control;
            if (ctl != null && ctl.IsHandleCreated && ctl.InvokeRequired)
                return (DialogResult)ctl.Invoke((Func<DialogResult>)(() => Message(owner, text, caption, buttons, icon, defaultButton)));
            using (var d = new MessageDialog(text, caption, buttons, icon, defaultButton))
            {
                var res = owner == null ? d.ShowDialog() : d.ShowDialog(owner);
                return res == DialogResult.None ? d.Result : res;
            }
        }

        public static DialogResult Message(string text, string caption,
            MessageBoxButtons buttons = MessageBoxButtons.OK, MessageBoxIcon icon = MessageBoxIcon.None)
        {
            return Message(null, text, caption, buttons, icon);
        }

        // ---------------- framed areas ----------------

        /// <summary>Wraps a list, tree, list box or similar in a 1 px rounded frame, keeping its place in the layout
        /// (dock, anchor, margin and table cell). Returns the frame.</summary>
        public static RoundFrame Frame(Control c)
        {
            var parent = c.Parent;
            var f = new RoundFrame { Dock = c.Dock, Anchor = c.Anchor, Margin = c.Margin, Bounds = c.Bounds, MinimumSize = c.MinimumSize, MaximumSize = c.MaximumSize };
            TableLayoutPanel tlp = parent as TableLayoutPanel; int col = 0, row = 0, cs = 1, rs = 1;
            if (tlp != null) { col = tlp.GetColumn(c); row = tlp.GetRow(c); cs = tlp.GetColumnSpan(c); rs = tlp.GetRowSpan(c); }
            int idx = parent == null ? -1 : parent.Controls.GetChildIndex(c);
            if (parent != null) parent.Controls.Remove(c);
            var lv = c as ListView; if (lv != null) lv.BorderStyle = BorderStyle.None;
            var lb = c as ListBox; if (lb != null) lb.BorderStyle = BorderStyle.None;
            var tv = c as TreeView; if (tv != null) tv.BorderStyle = BorderStyle.None;
            var tb = c as TextBox; if (tb != null) tb.BorderStyle = BorderStyle.None;
            var pn = c as Panel; if (pn != null) pn.BorderStyle = BorderStyle.None;
            c.Dock = DockStyle.Fill; c.Margin = Padding.Empty;
            f.Controls.Add(c);
            if (parent != null)
            {
                parent.Controls.Add(f);
                if (idx >= 0) parent.Controls.SetChildIndex(f, idx);
                if (tlp != null) { tlp.SetCellPosition(f, new TableLayoutPanelCellPosition(col, row)); tlp.SetColumnSpan(f, cs); tlp.SetRowSpan(f, rs); }
            }
            return f;
        }
    }

    /// <summary>Base class for every Konbini window: applies the theme's window chrome (Theme.Window).</summary>
    public class ThemedForm : Form
    {
        public ThemedForm() { Theme.Window(this); }
    }

    /// <summary>A 1 px rounded frame around one child (a list, tree, list box ...). Made by Theme.Frame.</summary>
    public class RoundFrame : Panel
    {
        public RoundFrame() { DoubleBuffered = true; ResizeRedraw = true; Padding = new Padding(2); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color pbg = Parent != null ? Parent.BackColor : Theme.Bg;
            Color inner = Controls.Count > 0 ? Controls[0].BackColor : Theme.Input;
            using (var b = new SolidBrush(pbg)) g.FillRectangle(b, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.RadiusControl))
            using (var f = new SolidBrush(inner))
            using (var p = new Pen(Theme.Border)) { g.FillPath(f, path); g.DrawPath(p, path); }
        }
    }

    public enum ButtonKind { Auto, Primary, Secondary, Ghost, Danger, Toolbar }

    /// <summary>Konbini's button: rounded, with hover, pressed, focus ring and disabled looks drawn from the theme.
    /// Kind Auto follows the old Control.Tag markers (Theme.Primary, Theme.DangerTag, Theme.ToggleOn), so existing callers
    /// keep working. Height follows Theme.ControlHeight (CompactHeight for Toolbar).</summary>
    public class RoundButton : Button
    {
        public ButtonKind Kind = ButtonKind.Auto;
        /// <summary>For buttons on a surface with its own colours (the Notes sidebar): used by Ghost/Toolbar kinds when set.</summary>
        public Color? SurfaceText, SurfaceHover;
        bool hover, down;

        public RoundButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            FlatStyle = FlatStyle.Flat; UseVisualStyleBackColor = false; AutoSize = true; Cursor = Cursors.Hand;
            Font = Theme.Body; Padding = new Padding(Theme.Space(3), 0, Theme.Space(3), 0);
            FlatAppearance.BorderSize = 0;
        }

        public ButtonKind Effective
        {
            get
            {
                if (Kind != ButtonKind.Auto) return Kind;
                string t = Tag as string;
                if (t == Theme.Primary) return ButtonKind.Primary;
                if (t == Theme.DangerTag) return ButtonKind.Danger;
                return ButtonKind.Secondary;
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            var ts = string.IsNullOrEmpty(Text) ? Size.Empty : TextRenderer.MeasureText(Text.Replace("&", ""), Font, new Size(int.MaxValue, 0), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            int w = ts.Width + Padding.Horizontal, h = Math.Max(Effective == ButtonKind.Toolbar ? Theme.CompactHeight : Theme.ControlHeight, ts.Height + Padding.Vertical + 2);
            if (Image != null) { w += Image.Width + (ts.Width > 0 ? Theme.Space(1) : 0); h = Math.Max(h, Image.Height + 8); }
            if (Effective == ButtonKind.Toolbar && string.IsNullOrEmpty(Text)) w = Math.Max(w, h);
            return new Size(Math.Max(w, Theme.Px(Effective == ButtonKind.Toolbar ? 28 : 56)), h);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; down = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); down = false; Invalidate(); }
        protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { down = true; Invalidate(); } }
        protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); down = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); down = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Color pbg = Parent != null ? Parent.BackColor : Theme.Bg;
            if (pbg.A < 255) pbg = Theme.Bg;
            using (var b = new SolidBrush(pbg)) g.FillRectangle(b, ClientRectangle);
            var kind = Effective; bool on = (Tag as string) == Theme.ToggleOn, en = Enabled;
            Color fill, fg, border, accentRing = Theme.Accent;
            switch (kind)
            {
                case ButtonKind.Primary:
                    fill = !en ? Theme.Border : down ? Theme.AccentHover : hover ? Theme.AccentHover : Theme.Accent; fg = en ? Color.White : Theme.Muted; border = fill; break;
                case ButtonKind.Ghost:
                case ButtonKind.Toolbar:
                    fill = !en ? pbg : down ? Theme.Selected : hover || on ? (on ? Theme.Selected : Theme.Hover) : pbg;
                    fg = !en ? Theme.Muted : on ? Theme.SelectedText : Theme.Text; border = fill;
                    if (SurfaceHover.HasValue && !on) fill = down || hover ? SurfaceHover.Value : pbg;
                    if (SurfaceText.HasValue && en && !on) fg = SurfaceText.Value;
                    border = fill; break;
                case ButtonKind.Danger:
                    fill = !en ? Theme.Input : down ? Theme.Selected : hover ? Theme.Hover : Theme.Input;
                    fg = en ? Theme.Danger : Theme.Muted; border = en && hover ? Theme.Danger : Theme.Border; break;
                default:
                    fill = !en ? Theme.Bg : down ? Theme.Selected : on ? Theme.Selected : hover ? Theme.Hover : Theme.Input;
                    fg = !en ? Theme.Muted : on ? Theme.SelectedText : Theme.Text; border = on ? Theme.Accent : hover && en ? Theme.Muted : Theme.Border; break;
            }
            bool ring = Focused && ShowFocusCues;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.RoundRect(rect, Theme.RadiusControl))
            using (var fb = new SolidBrush(fill))
            {
                g.FillPath(fb, path);
                if (border != fill) using (var p = new Pen(border)) g.DrawPath(p, path);
                if (ring) using (var p = new Pen(accentRing, 2f)) g.DrawPath(p, path);
            }
            var area = new Rectangle(Padding.Left, 0, Math.Max(1, Width - Padding.Horizontal), Height);
            if (Image != null)
            {
                int tw = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text.Replace("&", ""), Font, new Size(int.MaxValue, 0), TextFormatFlags.NoPrefix).Width;
                int total = Image.Width + (tw > 0 ? Theme.Space(1) : 0) + tw, x = Math.Max(Padding.Left, (Width - total) / 2);
                g.DrawImage(Image, x, (Height - Image.Height) / 2, Image.Width, Image.Height);
                area = new Rectangle(x + Image.Width + Theme.Space(1), 0, Math.Max(1, tw + 4), Height);
            }
            bool left = TextAlign == ContentAlignment.MiddleLeft || TextAlign == ContentAlignment.TopLeft || TextAlign == ContentAlignment.BottomLeft;
            TextRenderer.DrawText(g, Text, Font, area, fg, fill,
                (left ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter) | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.HidePrefix);
        }
    }

    /// <summary>The themed message box behind Theme.Message: self-drawn icon, wrapped text, Konbini buttons.
    /// Enter presses the default button, Esc the cancelling one, Ctrl+C copies the text.</summary>
    public sealed class MessageDialog : ThemedForm
    {
        public DialogResult Result = DialogResult.None;
        readonly string text, caption;

        public MessageDialog(string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
        {
            this.text = text ?? ""; this.caption = caption ?? "";
            Name = "KonbiniMessage"; AccessibleDescription = this.text;
            Text = this.caption; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; KeyPreview = true; BackColor = Theme.Card; ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;

            int pad = Theme.Space(5), isz = Theme.Px(32);
            bool hasIcon = icon != MessageBoxIcon.None;
            int textLeft = pad + (hasIcon ? isz + Theme.Space(4) : 0);
            var label = new Label { Text = this.text, AutoSize = false, UseMnemonic = false, Font = Theme.Body,
                ForeColor = Theme.Text, BackColor = Theme.Card, Location = new Point(textLeft, pad) };
            label.Size = TextRenderer.MeasureText(this.text, Theme.Body, new Size(Theme.Px(420), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            label.Width += 4;
            Controls.Add(label);
            int contentH = Math.Max(label.Height, hasIcon ? isz : 0);
            label.Top = pad + (hasIcon && label.Height < isz ? (isz - label.Height) / 2 : 0);
            if (hasIcon) Controls.Add(new MessageGlyph(icon) { Bounds = new Rectangle(pad, pad, isz, isz) });

            var defs = new List<DialogResult>();
            switch (buttons)
            {
                case MessageBoxButtons.OKCancel: defs.AddRange(new[] { DialogResult.OK, DialogResult.Cancel }); break;
                case MessageBoxButtons.YesNo: defs.AddRange(new[] { DialogResult.Yes, DialogResult.No }); break;
                case MessageBoxButtons.YesNoCancel: defs.AddRange(new[] { DialogResult.Yes, DialogResult.No, DialogResult.Cancel }); break;
                case MessageBoxButtons.RetryCancel: defs.AddRange(new[] { DialogResult.Retry, DialogResult.Cancel }); break;
                case MessageBoxButtons.AbortRetryIgnore: defs.AddRange(new[] { DialogResult.Abort, DialogResult.Retry, DialogResult.Ignore }); break;
                default: defs.Add(DialogResult.OK); break;
            }
            int di = defaultButton == MessageBoxDefaultButton.Button2 ? 1 : defaultButton == MessageBoxDefaultButton.Button3 ? 2 : 0;
            if (di >= defs.Count) di = 0;

            int footerH = Theme.ControlHeight + Theme.Space(3) * 2;
            var footer = new Panel { Dock = DockStyle.Bottom, Height = footerH, BackColor = Theme.Bg };
            Controls.Add(footer);
            var btns = new List<RoundButton>();
            for (int i = 0; i < defs.Count; i++)
            {
                var b = new RoundButton { Text = defs[i].ToString() == "OK" ? "OK" : defs[i].ToString(), DialogResult = defs[i], Kind = i == di ? ButtonKind.Primary : ButtonKind.Secondary,
                    Font = i == di ? Theme.Bold : Theme.Body };
                b.Width = Math.Max(Theme.Px(88), b.PreferredSize.Width);
                btns.Add(b); footer.Controls.Add(b);
            }
            int bw = 0; foreach (var b in btns) bw += b.Width + Theme.Space(2);
            bw -= Theme.Space(2);
            int cw = Math.Max(Theme.Px(340), Math.Max(textLeft + label.Width + pad, bw + Theme.Space(4) * 2));
            ClientSize = new Size(cw, pad + contentH + pad + footerH);
            int x = cw - Theme.Space(4);
            for (int i = btns.Count - 1; i >= 0; i--) { x -= btns[i].Width; btns[i].Location = new Point(x, Theme.Space(3)); x -= Theme.Space(2); }
            AcceptButton = btns[di];
            RoundButton cancel = null;
            for (int i = 0; i < btns.Count; i++) if (defs[i] == DialogResult.Cancel) cancel = btns[i];
            if (cancel == null) for (int i = 0; i < btns.Count; i++) if (defs[i] == DialogResult.No) cancel = btns[i];
            if (cancel == null && btns.Count == 1) cancel = btns[0];
            if (cancel == null) for (int i = 0; i < btns.Count; i++) if (defs[i] == DialogResult.Ignore) cancel = btns[i];
            CancelButton = cancel;
            Shown += delegate { btns[di].Focus(); };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.C))
            {
                try { Clipboard.SetText(caption + "\r\n\r\n" + text); } catch { }
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult != DialogResult.None) Result = DialogResult;
            else Result = CancelButton is Button ? ((Button)CancelButton).DialogResult : DialogResult.OK;
            base.OnFormClosing(e);
        }
    }

    /// <summary>The self-drawn icon of a message box: info, warning, error or question.</summary>
    sealed class MessageGlyph : Control
    {
        readonly MessageBoxIcon icon;
        public MessageGlyph(MessageBoxIcon icon) { this.icon = icon; DoubleBuffered = true; SetStyle(ControlStyles.Selectable, false); TabStop = false; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Card)) g.FillRectangle(b, ClientRectangle);
            int s = Math.Min(Width, Height) - 2;
            var r = new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s);
            string glyph; Color c;
            switch (icon)
            {
                case MessageBoxIcon.Error: glyph = "×"; c = Theme.Danger; break;
                case MessageBoxIcon.Warning: glyph = "!"; c = Color.FromArgb(217, 119, 6); break;
                case MessageBoxIcon.Question: glyph = "?"; c = Theme.Accent; break;
                default: glyph = "i"; c = Theme.Accent; break;
            }
            if (icon == MessageBoxIcon.Warning)
            {
                var pts = new[] { new PointF(r.X + r.Width / 2, r.Y + 1), new PointF(r.Right - 1, r.Bottom - 2), new PointF(r.X + 1, r.Bottom - 2) };
                using (var br = new SolidBrush(c)) g.FillPolygon(br, pts);
                using (var pen = new Pen(c, 3f) { LineJoin = LineJoin.Round }) g.DrawPolygon(pen, pts);
            }
            else using (var br = new SolidBrush(c)) g.FillEllipse(br, r);
            using (var f = new Font("Segoe UI Semibold", s * 0.5f * 0.75f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var wb = new SolidBrush(Color.White))
            {
                var tr = r; if (icon == MessageBoxIcon.Warning) tr.Y += s * 0.12f;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString(glyph, f, wb, tr, sf);
            }
        }
    }
}
