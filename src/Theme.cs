using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Konbini
{
    public static partial class Theme
    {
        public static readonly Color Accent = Color.FromArgb(59, 130, 246);
        public static readonly Color AccentHover = Color.FromArgb(37, 99, 235);

        // Palette for the active theme (see Refresh).
        public static Color Bg, Card, Input, Border, Hover, Text, Muted, Selected, SelectedText;
        public static Color Sidebar, SidebarText, SidebarMuted, SidebarSel, SidebarInput;
        public static bool IsDark;

        /// <summary>A point size scaled by the user's text-size setting (Settings.TextScale, read at start-up).</summary>
        public static float Pt(float points) { return points * Settings.TextScale / 100f; }
        /// <summary>A pixel measure (row height, button height) that grows with the text size.</summary>
        public static int Px(int pixels) { return (int)Math.Round(pixels * Settings.TextScale / 100f); }
        public static readonly Font Body = new Font("Segoe UI", Pt(9.5f));
        public static readonly Font Title = new Font("Segoe UI Semibold", Pt(18f));
        public static readonly Font Bold = new Font("Segoe UI Semibold", Pt(9.5f));
        public static readonly Font Small = new Font("Segoe UI Semibold", Pt(8.25f));

        // Control.Tag markers that tell Apply how to colour a control.
        public const string Primary = "primary", MutedTag = "muted", SidebarTag = "sidebar", ToggleOn = "toggle-on", ToggleOff = "toggle-off";

        static Theme() { Refresh(); }

        public static void Refresh()
        {
            IsDark = Settings.ThemeMode == Settings.ThemeDark ||
                     (Settings.ThemeMode == Settings.ThemeSystem && SystemPrefersDark());
            if (IsDark)
            {
                // Soft neutral greys (like Obsidian's default dark): lower contrast than near-black, easier on the eyes.
                Bg = Color.FromArgb(30, 30, 30); Card = Color.FromArgb(36, 36, 36); Input = Color.FromArgb(45, 45, 45);
                Border = Color.FromArgb(60, 60, 60); Hover = Color.FromArgb(52, 52, 52);
                Text = Color.FromArgb(218, 218, 218); Muted = Color.FromArgb(150, 150, 150);
                Selected = Color.FromArgb(40, 56, 84); SelectedText = Color.FromArgb(147, 197, 253);
                Sidebar = Color.FromArgb(38, 38, 38); SidebarSel = Color.FromArgb(52, 52, 52); SidebarInput = Color.FromArgb(46, 46, 46);
                SidebarText = Color.FromArgb(210, 210, 210); SidebarMuted = Color.FromArgb(138, 138, 138);
            }
            else
            {
                Bg = Color.FromArgb(243, 244, 246); Card = Color.White; Input = Color.White;
                Border = Color.FromArgb(222, 225, 230); Hover = Color.FromArgb(236, 238, 242);
                Text = Color.FromArgb(22, 24, 29); Muted = Color.FromArgb(107, 112, 122);
                Selected = Color.FromArgb(219, 234, 254); SelectedText = Color.FromArgb(29, 78, 216);
                Sidebar = Color.FromArgb(24, 26, 31); SidebarSel = Color.FromArgb(44, 47, 55); SidebarInput = Color.FromArgb(38, 40, 47);
                SidebarText = Color.FromArgb(220, 222, 228); SidebarMuted = Color.FromArgb(125, 130, 141);
            }
        }

        public static bool SystemPrefersDark()
        {
            try
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    return v is int && (int)v == 0;
                }
            }
            catch { return false; }
        }

        public static RoundButton PrimaryButton(string text)
        {
            return new RoundButton { Text = text, Kind = ButtonKind.Primary, Font = Bold, Tag = Primary };
        }

        public static RoundButton SecondaryButton(string text)
        {
            return new RoundButton { Text = text, Kind = ButtonKind.Secondary };
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ButtonBase, object> glyphHooked = new System.Runtime.CompilerServices.ConditionalWeakTable<ButtonBase, object>();

        /// <summary>Paints the check box / radio circle over the flat one: accent fill and a white mark when on, an outline
        /// when off. The flat glyph alone is a light tick on a dark-grey box, which barely shows in dark mode.</summary>
        private static void HookGlyph(ButtonBase b)
        {
            object seen;
            if (glyphHooked.TryGetValue(b, out seen)) return;
            glyphHooked.Add(b, null);
            b.Paint += (s, e) =>
            {
                var cb = b as CheckBox; var rb = b as RadioButton;
                bool on = cb != null ? cb.CheckState != CheckState.Unchecked : rb != null && rb.Checked;
                const int size = 13;
                var r = new Rectangle(0, (b.Height - size) / 2, size - 1, size - 1);
                if (cb != null && cb.CheckAlign != ContentAlignment.MiddleLeft) return; // only the layout we draw for
                if (rb != null && rb.CheckAlign != ContentAlignment.MiddleLeft) return;
                var g = e.Graphics;
                using (var clear = new SolidBrush(b.BackColor)) g.FillRectangle(clear, r.X - 1, r.Y - 1, size + 2, size + 2);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                Color fill = !b.Enabled ? Border : on ? Accent : Input, edge = !b.Enabled ? Border : on ? Accent : Muted;
                using (var path = rb != null ? Circle(r) : RoundRect(r, 3))
                {
                    using (var f = new SolidBrush(fill)) g.FillPath(f, path);
                    using (var p = new Pen(edge, 1.2f)) g.DrawPath(p, path);
                }
                if (!on) return;
                if (rb != null) { using (var d = new SolidBrush(Color.White)) g.FillEllipse(d, r.X + 3.5f, r.Y + 3.5f, size - 8, size - 8); return; }
                using (var p = new Pen(Color.White, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (cb.CheckState == CheckState.Indeterminate) g.DrawLine(p, r.X + 3, r.Y + size / 2f, r.Right - 3, r.Y + size / 2f);
                    else g.DrawLines(p, new[] { new PointF(r.X + 3, r.Y + 6.5f), new PointF(r.X + 5.3f, r.Y + 9), new PointF(r.Right - 2.8f, r.Y + 3.6f) });
                }
            };
        }

        private static GraphicsPath Circle(Rectangle r) { var p = new GraphicsPath(); p.AddEllipse(r); return p; }

        /// <summary>A right-click menu in theme colours (the default renderer is always light).</summary>
        /// <param name="keep">True for a menu that is built once and shown again; otherwise it is disposed after it closes.</param>
        public static ContextMenuStrip Menu(bool keep = false)
        {
            var m = new ContextMenuStrip { ShowImageMargin = false, Font = Body, Renderer = new MenuRenderer() };
            m.Opened += delegate { RoundWindow(m.Handle); };
            m.Opening += delegate { m.BackColor = Card; foreach (ToolStripItem i in m.Items) i.ForeColor = i.Enabled ? Text : Muted; };
            // Menus are built per use and shown once: free their window and items after they close (after the click has been handled).
            if (!keep) m.Closed += delegate
            {
                var ctx = System.Threading.SynchronizationContext.Current;
                if (ctx != null) ctx.Post(delegate { DisposeMenu(m); }, null);
            };
            return m;
        }

        /// <summary>Frees a closed menu completely: item images, submenu drop-downs (each owns a window) and the menu's own window.</summary>
        static void DisposeMenu(ContextMenuStrip m)
        {
            try
            {
                if (m.IsDisposed || m.Visible) return;
                var imgs = new System.Collections.Generic.List<Image>();
                var todo = new System.Collections.Generic.Stack<ToolStripItemCollection>();
                todo.Push(m.Items);
                while (todo.Count > 0)
                    foreach (ToolStripItem i in todo.Pop())
                    {
                        if (i.Image != null) imgs.Add(i.Image);
                        var d = i as ToolStripDropDownItem;
                        if (d != null && d.HasDropDownItems) { d.DropDown.Close(); todo.Push(d.DropDownItems); }
                    }
                m.Dispose();
                foreach (var im in imgs) try { im.Dispose(); } catch { }
            }
            catch { }
        }

        /// <summary>Red for destructive actions, readable on both themes.</summary>
        public static Color Danger { get { return IsDark ? Color.FromArgb(239, 68, 68) : Color.FromArgb(220, 38, 38); } }
        public const string DangerTag = "danger";
        /// <summary>Marks a menu item or button as destructive: its text stays red (menus keep it red on hover too).</summary>
        public static T MarkDanger<T>(T item) where T : class
        {
            var mi = item as ToolStripItem; if (mi != null) mi.Tag = DangerTag;
            var b = item as Button; if (b != null) { b.Tag = DangerTag; b.ForeColor = Danger; }
            return item;
        }

        private class MenuRenderer : ToolStripRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            { using (var b = new SolidBrush(Card)) e.Graphics.FillRectangle(b, e.AffectedBounds); }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            { using (var p = new Pen(Border)) e.Graphics.DrawRectangle(p, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = RoundRect(new RectangleF(3, 1, e.Item.Width - 7, e.Item.Height - 3), RadiusControl - 1))
                using (var b = new SolidBrush(Hover)) e.Graphics.FillPath(b, path);
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            { e.TextColor = !e.Item.Enabled ? Muted : (e.Item.Tag as string) == DangerTag ? Danger : Text; base.OnRenderItemText(e); }
            // the default tick is a dark glyph that vanishes on a dark menu: draw an accent tick instead
            protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
            {
                var r = e.ImageRectangle; var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float s = Math.Min(r.Width, r.Height) * 0.7f, x = r.X + (r.Width - s) / 2, y = r.Y + (r.Height - s) / 2;
                using (var p = new Pen(Accent, Math.Max(2f, s / 7f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                    g.DrawLines(p, new[] { new PointF(x + s * 0.15f, y + s * 0.55f), new PointF(x + s * 0.42f, y + s * 0.8f), new PointF(x + s * 0.88f, y + s * 0.22f) });
            }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            { using (var p = new Pen(Border)) e.Graphics.DrawLine(p, 4, e.Item.Height / 2, e.Item.Width - 4, e.Item.Height / 2); }
        }

        public static Label MutedLabel(string text)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = Muted, Tag = MutedTag };
        }

        // Recolours a control tree for the current theme. Safe to call repeatedly.
        public static void Apply(Control c) { Apply(c, Bg); }

        private static void Apply(Control c, Color bg)
        {
            if (Equals(c.Tag, SidebarTag)) return;
            string tag = c.Tag as string;
            Color childBg = bg;

            if (c is Card)
            {
                c.BackColor = bg;          // corners show the parent colour
                c.ForeColor = Text;
                childBg = Card;
                c.Invalidate();
            }
            else if (c is RoundButton)
            {
                c.BackColor = bg; c.ForeColor = Text; c.Invalidate();   // drawn from the theme palette in OnPaint
            }
            else if (c is Button)
            {
                var b = (Button)c;
                if (tag == Primary)
                {
                    b.BackColor = Accent; b.ForeColor = Color.White;
                }
                else if (tag == DangerTag)
                {
                    b.BackColor = Input; b.ForeColor = b.Enabled ? Danger : Muted; b.FlatAppearance.BorderColor = Border;
                    b.FlatAppearance.MouseOverBackColor = Hover; b.FlatAppearance.MouseDownBackColor = Selected;
                }
                else
                {
                    bool on = tag == ToggleOn;
                    b.BackColor = on ? Selected : Input;
                    b.ForeColor = on ? SelectedText : Text;
                    b.FlatAppearance.BorderColor = on ? Accent : Border;
                    b.FlatAppearance.MouseOverBackColor = on ? Selected : Hover;
                    b.FlatAppearance.MouseDownBackColor = Selected;
                }
            }
            else if (c is CheckBox && ((CheckBox)c).Appearance == Appearance.Button)
            {
                var cb = (CheckBox)c;
                cb.BackColor = Input; cb.ForeColor = Text;
                cb.FlatAppearance.BorderColor = Border;
                cb.FlatAppearance.CheckedBackColor = Selected;
                cb.FlatAppearance.MouseOverBackColor = Hover;
            }
            else if (c is CheckBox || c is RadioButton)
            {
                var bb = (ButtonBase)c;
                bb.FlatStyle = FlatStyle.Flat;   // flat glyphs follow our colours instead of the white system box
                bb.FlatAppearance.BorderColor = Muted;
                bb.FlatAppearance.CheckedBackColor = Input;
                bb.FlatAppearance.MouseOverBackColor = bg;
                c.BackColor = bg; c.ForeColor = Text;
                HookGlyph(bb);
            }
            else if (c is TextBox)
            {
                c.BackColor = Input; c.ForeColor = Text;
                // A framed input (Ui.Frame) draws its own border around a borderless box.
                ((TextBox)c).BorderStyle = c.Parent is InputFrame ? BorderStyle.None : BorderStyle.FixedSingle;
                Ui.WordDelete((TextBox)c);
                NativeTheme(c, IsDark ? "DarkMode_CFD" : null);
            }
            else if (c is NumBox)
            {
                var n = (NumBox)c;
                n.BackColor = bg; n.Inner.BackColor = Input; n.Inner.ForeColor = Text;
                n.Invalidate();
                return; // its inner TextBox is styled by NumBox itself
            }
            else if (c is ComboBox)
            {
                var cbx = (ComboBox)c;
                // Light: native look (has a visible border). Dark: flat so our colours are used.
                cbx.FlatStyle = IsDark || cbx is FlatCombo ? FlatStyle.Flat : FlatStyle.Standard;
                c.BackColor = Input; c.ForeColor = Text;
                NativeTheme(c, IsDark ? "DarkMode_CFD" : null);
            }
            else if (c is ListView)
            {
                c.BackColor = childBg; c.ForeColor = Text;
                ListViewTheme((ListView)c);
            }
            else if (c is ListBox)
            {
                c.BackColor = Input; c.ForeColor = Text;
            }
            else if (c is Label)
            {
                c.ForeColor = tag == MutedTag ? Muted : Text;
                c.BackColor = c.Parent is ListView ? c.Parent.BackColor : bg;
            }
            else
            {
                c.ForeColor = Text;
                c.BackColor = bg;
                if (c is SlimProgress) c.Invalidate();
            }
            var sc = c as ScrollableControl;
            if (sc != null && sc.AutoScroll && !SlimScrolling.Attach(c)) ScrollbarTheme(sc);
            var tb = c as TextBoxBase;
            if (tb != null && tb.Multiline && !SlimScrolling.Attach(c)) ScrollbarTheme(tb);
            if (c is ListView || c is ListBox || c is TreeView) SlimScrolling.Attach(c);
            foreach (Control child in c.Controls) Apply(child, c is ListView ? c.BackColor : childBg);
        }

        // ---- native dark-mode hooks (no-ops on older Windows) ----

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr h, string app, string id);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        private static void WhenCreated(Control c, Action a)
        {
            if (c.IsHandleCreated) { a(); return; }
            // One handle-created hook per control and call site: a later call only replaces the pending action,
            // so repeated Theme.Apply on a handle-less control doesn't pile up handlers.
            var key = a.Method;
            PendingCreate box;
            if (!pendingCreate.TryGetValue(c, out box)) { box = new PendingCreate(); pendingCreate.Add(c, box); }
            bool had = box.Actions.ContainsKey(key);
            box.Actions[key] = a;
            if (had) return;
            if (box.Hooked) return;
            box.Hooked = true;
            c.HandleCreated += delegate { foreach (var act in new List<Action>(box.Actions.Values)) act(); box.Actions.Clear(); box.Hooked = false; };
        }

        private class PendingCreate { public readonly Dictionary<System.Reflection.MethodInfo, Action> Actions = new Dictionary<System.Reflection.MethodInfo, Action>(); public bool Hooked; }
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, PendingCreate> pendingCreate = new System.Runtime.CompilerServices.ConditionalWeakTable<Control, PendingCreate>();

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, object> scrollHooked = new System.Runtime.CompilerServices.ConditionalWeakTable<Control, object>();

        /// <summary>Dark scrollbars on every auto-scrolling panel (the default is a white bar). Re-applied when the handle is
        /// made, the colours change, or the size changes (a bar that appears later picks up the theme then).</summary>
        internal static void NativeScrollbar(Control c) { ScrollbarTheme(c); }

        private static void ScrollbarTheme(Control c)
        {
            object seen;
            if (!scrollHooked.TryGetValue(c, out seen))
            {
                var st = new SbState();
                scrollHooked.Add(c, st);
                seen = st;
                // SetWindowTheme only when the theme (or the window handle) changed, not on every size tick.
                EventHandler again = delegate { ApplySb(c, st); };
                c.HandleCreated += delegate { st.Applied = false; ApplySb(c, st); };
                c.BackColorChanged += again; c.SizeChanged += again;
            }
            ApplySb(c, (SbState)seen);
        }

        private class SbState { public bool Applied, Dark; }

        private static void ApplySb(Control c, SbState st)
        {
            if (!c.IsHandleCreated) return;
            if (st.Applied && st.Dark == IsDark) return;
            try { SetWindowTheme(c.Handle, IsDark ? "DarkMode_Explorer" : null, null); st.Applied = true; st.Dark = IsDark; } catch { }
        }

        /// <summary>Gives a Dock=Fill scrollable control (panel, list, tree, multi-line text box) the slim themed scrollbar in place of
        /// the native one. Safe to call repeatedly; the swap happens when the app is idle (SlimScrolling.Flush() does it now).</summary>
        public static bool SlimScroll(Control c) { return SlimScrolling.Attach(c, true); }

        internal static void NativeTheme(Control c, string name)
        {
            WhenCreated(c, () => { try { SetWindowTheme(c.Handle, name, null); } catch { } });
        }

        private static void ListViewTheme(ListView lv)
        {
            WhenCreated(lv, () =>
            {
                try
                {
                    string t = IsDark ? "DarkMode_ItemsView" : "ItemsView";
                    SetWindowTheme(lv.Handle, t, null);
                    IntPtr header = SendMessage(lv.Handle, 0x101F /* LVM_GETHEADER */, IntPtr.Zero, IntPtr.Zero);
                    if (header != IntPtr.Zero) SetWindowTheme(header, t, null);
                }
                catch { }
            });
        }

        /// <summary>Kept for old callers: same as Window.</summary>
        public static void TitleBar(Form f) { Window(f); }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // Rounded surface with an optional small heading; replaces GroupBox.
    public class Card : Panel
    {
        private string title;
        public int Radius = Theme.RadiusCard;

        public Card()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            Padding = new Padding(Theme.Space(4), Theme.Space(3), Theme.Space(4), Theme.Space(3));
        }

        public string Title
        {
            get { return title; }
            set { title = value; Padding = new Padding(Theme.Space(4), string.IsNullOrEmpty(value) ? Theme.Space(3) : Theme.Px(40), Theme.Space(4), Theme.Space(3)); Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Radius))
            using (var fill = new SolidBrush(Theme.Card))
            using (var pen = new Pen(Theme.Border))
            {
                g.FillPath(fill, path);
                g.DrawPath(pen, path);
            }
            if (!string.IsNullOrEmpty(title))
                TextRenderer.DrawText(g, title.ToUpperInvariant(), Theme.Small, new Point(Theme.Space(4), Theme.Space(4)), Theme.Muted);
        }
    }

    // Thin rounded progress bar in the accent colour.
    /// <summary>A borderless TextBox centred in a panel that draws the border, so the input can be any height
    /// (a plain single-line TextBox is always exactly one line tall). Made by Ui.Frame.</summary>
    public class InputFrame : Panel
    {
        public readonly TextBox Box;
        public InputFrame(TextBox box)
        {
            Box = box;
            DoubleBuffered = true; ResizeRedraw = true;
            Width = box.Width; Margin = box.Margin; Dock = box.Dock;
            box.Dock = DockStyle.None; box.Margin = Padding.Empty; box.BorderStyle = BorderStyle.None;
            Controls.Add(box);
            box.GotFocus += delegate { Invalidate(); };
            box.LostFocus += delegate { Invalidate(); };
            Click += delegate { box.Focus(); };
            Cursor = Cursors.IBeam;
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int pad = Math.Max(4, Box.Height / 4);
            Box.SetBounds(pad, Math.Max(0, (Height - Box.Height) / 2), Math.Max(10, Width - 2 * pad), Box.Height);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            Box.BackColor = Theme.Input;
            using (var b = new SolidBrush(Parent != null ? Parent.BackColor : Theme.Bg)) g.FillRectangle(b, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.RadiusControl))
            using (var fill = new SolidBrush(Theme.Input))
            using (var p = new Pen(Box.Focused ? Theme.Accent : Theme.Border)) { g.FillPath(fill, path); g.DrawPath(p, path); }
        }
    }

    /// <summary>A drop-down list whose closed box is painted entirely here, double-buffered: background, selected
    /// text, chevron and a 1 px border matching InputFrame. Nothing native is drawn over or clipped, so it doesn't
    /// flicker on hover, and its size comes only from Width and ItemHeight. The open list uses DrawItem as usual.</summary>
    public class FlatCombo : ComboBox
    {
        private bool hover;

        public FlatCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        // With larger text the fixed widths set by tools would cut the words off: grow to fit the longest item.
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Settings.TextScale <= 100 || Items.Count == 0) return;
            int w = 0;
            foreach (var it in Items) w = Math.Max(w, TextRenderer.MeasureText(GetItemText(it), Font).Width);
            Width = Math.Max(Width, w + Math.Max(16, Height * 3 / 4) + 18);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var r = ClientRectangle;
            Color bg = Theme.Input, fg = Enabled ? Theme.Text : Theme.Muted;
            Color pbg = Parent != null ? Parent.BackColor : Theme.Bg;
            using (var b = new SolidBrush(pbg)) g.FillRectangle(b, r);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.RadiusControl))
            using (var b = new SolidBrush(bg)) g.FillPath(b, path);
            int arrowW = Math.Max(16, Height * 3 / 4);
            string text = SelectedIndex >= 0 ? GetItemText(SelectedItem) : Text;
            TextRenderer.DrawText(g, text, Font, new Rectangle(8, 0, Math.Max(0, Width - arrowW - 10), Height), fg, bg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            float cx = Width - arrowW / 2f - 2, cy = Height / 2f, rr = Math.Max(3f, Height / 8f);
            using (var p = new Pen(hover || DroppedDown ? Theme.Text : Theme.Muted, 1.6f))
                g.DrawLines(p, new[] { new PointF(cx - rr, cy - rr / 2), new PointF(cx, cy + rr / 2), new PointF(cx + rr, cy - rr / 2) });
            Color border = Focused || DroppedDown ? Theme.Accent : hover ? Theme.Muted : Theme.Border;
            using (var path = Theme.RoundRect(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Theme.RadiusControl))
            using (var p = new Pen(border)) g.DrawPath(p, path);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
        }

        // Items in the open list, in the theme's colours.
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool sel = (e.State & DrawItemState.Selected) != 0 && (e.State & DrawItemState.ComboBoxEdit) == 0;
            Color bg = sel ? Theme.Selected : Theme.Input, fg = sel ? Theme.SelectedText : Theme.Text;
            using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
            if (e.Index >= 0)
                TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, new Rectangle(e.Bounds.X + 3, e.Bounds.Y, e.Bounds.Width - 4, e.Bounds.Height), fg, bg,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            base.OnDrawItem(e);
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); if (!hover) { hover = true; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover) { hover = false; Invalidate(); } }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnDropDown(EventArgs e) { base.OnDropDown(e); Invalidate(); Theme.RoundComboList(this); }
        protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    }

    public class SlimProgress : Control
    {
        private int max = 100, val;
        public SlimProgress() { DoubleBuffered = true; ResizeRedraw = true; Height = 6; }
        public int Maximum { get { return max; } set { max = Math.Max(1, value); Invalidate(); } }
        public int Value { get { return val; } set { val = Math.Max(0, Math.Min(max, value)); Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = 6, y = (Height - h) / 2f;
            using (var track = Theme.RoundRect(new RectangleF(0, y, Width - 1, h), h / 2))
            using (var b = new SolidBrush(Theme.Border)) g.FillPath(b, track);
            float w = (Width - 1) * val / (float)max;
            if (w >= h)
                using (var bar = Theme.RoundRect(new RectangleF(0, y, w, h), h / 2))
                using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, bar);
        }
    }
}
