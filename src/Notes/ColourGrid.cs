using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>A self-painted colour chooser: a grid of rounded squares (no hex text), an optional "Recent" row and a "More…" row.
    /// Squares show a colour name as a tooltip; the one matching <see cref="Current"/> carries a tick. Arrows move, Enter picks.</summary>
    public sealed class ColourGrid : Control
    {
        sealed class Cell { public Rectangle R; public Color? C; public string Name; public bool More; }

        /// <summary>A colour was picked (null = the "Default"/"None" square).</summary>
        public event Action<Color?> Picked;
        /// <summary>"More…" was clicked.</summary>
        public event Action MoreRequested;
        /// <summary>Esc was pressed.</summary>
        public event Action CloseRequested;

        readonly List<Cell> cells = new List<Cell>();
        readonly List<string> labels = new List<string>();
        readonly ToolTip tip = Theme.Tip();
        readonly string noneName;
        readonly Color[] colours; readonly string[] names; readonly int cols;
        readonly List<Color> recent;
        Rectangle recentLabel, moreRule;
        int hot = -1;
        Color? current;
        int tipFor = -1;

        public ColourGrid(string noneName, Color[] colours, string[] names, int cols, IList<Color> recent)
        {
            this.noneName = noneName; this.colours = colours; this.names = names; this.cols = Math.Max(1, cols);
            this.recent = new List<Color>(recent ?? new Color[0]);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true; Cursor = Cursors.Default; Tag = "colourgrid";
            BuildLayout();
        }

        /// <summary>The colour applied at the caret/selection (null = default / none). Draws the tick.</summary>
        public Color? Current { get { return current; } set { current = value; Invalidate(); } }

        /// <summary>The texts the grid paints (never a hex code). For tests.</summary>
        public IList<string> Labels { get { return labels.AsReadOnly(); } }
        /// <summary>Names of the colour squares, in order, starting with the Default/None square. For tests.</summary>
        public IList<string> CellNames { get { var l = new List<string>(); foreach (var c in cells) if (!c.More) l.Add(c.Name); return l; } }
        /// <summary>Number of squares (Default/None, colours and recent ones), not counting "More…". For tests.</summary>
        public int SquareCount { get { int n = 0; foreach (var c in cells) if (!c.More) n++; return n; } }
        /// <summary>True when the square at <paramref name="i"/> carries the tick.</summary>
        public bool IsTicked(int i) { return i >= 0 && i < cells.Count && IsCurrent(cells[i]); }

        static int S(int v) { return Theme.Px(v); }

        void BuildLayout()
        {
            cells.Clear(); labels.Clear();
            int sq = S(22), gap = S(6), pad = S(10);
            int w = pad * 2 + cols * sq + (cols - 1) * gap;
            int y = pad;
            var list = new List<Cell>();
            list.Add(new Cell { C = null, Name = noneName });
            for (int i = 0; i < colours.Length; i++) list.Add(new Cell { C = colours[i], Name = i < names.Length ? names[i] : "Colour" });
            for (int i = 0; i < list.Count; i++)
            {
                list[i].R = new Rectangle(pad + (i % cols) * (sq + gap), y + (i / cols) * (sq + gap), sq, sq);
                cells.Add(list[i]);
            }
            y += ((list.Count + cols - 1) / cols) * (sq + gap);
            if (recent.Count > 0)
            {
                y += S(2);
                recentLabel = new Rectangle(pad, y, w - pad * 2, S(16)); labels.Add("Recent");
                y += S(18);
                for (int i = 0; i < recent.Count && i < 6; i++)
                    cells.Add(new Cell { C = recent[i], Name = "Recent colour", R = new Rectangle(pad + i * (sq + gap), y, sq, sq) });
                y += sq + gap;
            }
            else recentLabel = Rectangle.Empty;
            moreRule = new Rectangle(pad, y, w - pad * 2, 1);
            y += S(4);
            cells.Add(new Cell { More = true, Name = "More…", R = new Rectangle(S(4), y, w - S(8), S(28)) }); labels.Add("More…");
            y += S(28) + S(6);
            Size = new Size(w, y);
        }

        bool IsCurrent(Cell c)
        {
            return !c.More && c.C.HasValue && current.HasValue && (c.C.Value.ToArgb() & 0xFFFFFF) == (current.Value.ToArgb() & 0xFFFFFF);
        }

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (!recentLabel.IsEmpty) TextRenderer.DrawText(g, "Recent", Theme.Small, recentLabel, Theme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            using (var rule = new Pen(Theme.Border)) g.DrawLine(rule, moreRule.Left, moreRule.Top, moreRule.Right, moreRule.Top);
            for (int i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                if (c.More) { PaintMore(g, c, i == hot); continue; }
                PaintSquare(g, c, i == hot);
            }
        }

        void PaintMore(Graphics g, Cell c, bool isHot)
        {
            if (isHot)
                using (var p = Theme.RoundRect(c.R, S(5))) using (var br = new SolidBrush(Theme.Hover)) g.FillPath(br, p);
            TextRenderer.DrawText(g, "More…", Theme.Body, new Rectangle(c.R.X + S(8), c.R.Y, c.R.Width - S(16), c.R.Height), Theme.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        void PaintSquare(Graphics g, Cell c, bool isHot)
        {
            var r = new RectangleF(c.R.X + 0.5f, c.R.Y + 0.5f, c.R.Width - 1, c.R.Height - 1);
            using (var path = Theme.RoundRect(r, S(5)))
            {
                if (c.C.HasValue)
                {
                    using (var br = new SolidBrush(c.C.Value)) g.FillPath(br, path);
                    using (var p = new Pen(Color.FromArgb(70, 128, 128, 128))) g.DrawPath(p, path);
                }
                else
                {   // Default / None: an empty square with a slash
                    using (var br = new SolidBrush(Theme.Card)) g.FillPath(br, path);
                    var state = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    using (var p = new Pen(Color.FromArgb(220, 38, 38), Math.Max(1.5f, S(2) * 0.8f))) g.DrawLine(p, r.Left, r.Bottom, r.Right, r.Top);
                    g.Restore(state);
                    using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
                }
            }
            if (IsCurrent(c)) DrawTick(g, c.R, c.C.Value);
            if (isHot)
            {
                var ring = new RectangleF(c.R.X - 2.5f, c.R.Y - 2.5f, c.R.Width + 4, c.R.Height + 4);
                using (var path = Theme.RoundRect(ring, S(7))) using (var p = new Pen(Theme.Accent, 2f)) g.DrawPath(p, path);
            }
        }

        static void DrawTick(Graphics g, Rectangle r, Color on)
        {
            double lum = 0.299 * on.R + 0.587 * on.G + 0.114 * on.B;
            var col = lum < 150 ? Color.White : Color.FromArgb(17, 24, 39);
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            using (var p = new Pen(col, Math.Max(2f, S(2))) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                g.DrawLines(p, new[] { new PointF(x + w * 0.24f, y + h * 0.52f), new PointF(x + w * 0.43f, y + h * 0.70f), new PointF(x + w * 0.76f, y + h * 0.31f) });
        }

        // ---------- mouse ----------

        int HitTest(Point p)
        {
            for (int i = 0; i < cells.Count; i++) if (cells[i].R.Contains(p)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = HitTest(e.Location);
            if (i != hot) { hot = i; Invalidate(); }
            if (i != tipFor)
            {
                tipFor = i;
                try
                {
                    if (i < 0 || cells[i].More) tip.Hide(this);
                    else tip.Show(cells[i].Name, this, cells[i].R.Left, cells[i].R.Bottom + S(6), 4000);
                }
                catch (ObjectDisposedException) { }
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hot != -1) { hot = -1; Invalidate(); }
            tipFor = -1; try { tip.Hide(this); } catch (ObjectDisposedException) { }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int i = HitTest(e.Location);
            if (i >= 0) Activate(i);
        }

        /// <summary>Picks the square at <paramref name="i"/> (the index in <see cref="CellNames"/> order; the last index is "More…"). Public for tests.</summary>
        public void Activate(int i)
        {
            if (i < 0 || i >= cells.Count) return;
            var c = cells[i];
            if (c.More) { var m = MoreRequested; if (m != null) m(); return; }
            var h = Picked; if (h != null) h(c.C);
        }

        /// <summary>Picks the square with this name (the first match). Public for tests.</summary>
        public bool ActivateNamed(string name)
        {
            for (int i = 0; i < cells.Count; i++) if (!cells[i].More && cells[i].Name == name) { Activate(i); return true; }
            return false;
        }

        // ---------- keyboard ----------

        protected override bool IsInputKey(Keys k)
        {
            var key = k & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.Enter || key == Keys.Escape || key == Keys.Home || key == Keys.End || base.IsInputKey(k);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (HandleKey(e.KeyCode)) e.Handled = e.SuppressKeyPress = true;
        }

        /// <summary>Handles a navigation key (arrows, Home/End, Enter, Esc). True if it was one. The popup forwards its keys here.</summary>
        public bool HandleKey(Keys key)
        {
            switch (key)
            {
                case Keys.Escape: { var h = CloseRequested; if (h != null) h(); return true; }
                case Keys.Enter:
                case Keys.Space: if (hot >= 0) Activate(hot); return true;
                case Keys.Home: MoveTo(0); return true;
                case Keys.End: MoveTo(cells.Count - 1); return true;
                case Keys.Left: Step(-1); return true;
                case Keys.Right: Step(1); return true;
                case Keys.Up: Vertical(-1); return true;
                case Keys.Down: Vertical(1); return true;
            }
            return false;
        }

        void MoveTo(int i) { hot = Math.Max(0, Math.Min(cells.Count - 1, i)); Invalidate(); }

        int Start()
        {
            for (int i = 0; i < cells.Count; i++) if (IsCurrent(cells[i])) return i;
            return 0;
        }

        void Step(int d) { if (hot < 0) { MoveTo(Start()); return; } MoveTo((hot + d + cells.Count) % cells.Count); }

        void Vertical(int d)
        {
            if (hot < 0) { MoveTo(Start()); return; }
            var cur = cells[hot]; int cx = cur.R.X + cur.R.Width / 2;
            int best = -1, bestRowDist = int.MaxValue, bestX = int.MaxValue;
            for (int i = 0; i < cells.Count; i++)
            {
                var r = cells[i].R; int dy = (r.Y - cur.R.Y) * d;
                if (dy <= 0) continue;                       // not in the wanted direction
                int dx = Math.Abs(r.X + r.Width / 2 - cx);
                if (dy < bestRowDist || (dy == bestRowDist && dx < bestX)) { best = i; bestRowDist = dy; bestX = dx; }
            }
            if (best >= 0) MoveTo(best);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Shows a <see cref="ColourGrid"/> in a borderless owned window under a control. Closes on pick, Esc or a click elsewhere,
    /// is disposed after it closes, and calls <c>onClosed</c> (to give the editor its focus back).</summary>
    public static class ColourPopup
    {
        sealed class PopupForm : ThemedForm
        {
            public readonly ColourGrid Grid;
            bool closing;
            public PopupForm(ColourGrid grid)
            {
                Grid = grid;
                FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; KeyPreview = true;
                Padding = new Padding(1); BackColor = Theme.Border;
                grid.Dock = DockStyle.Fill; Controls.Add(grid);
                ClientSize = new Size(grid.Width + 2, grid.Height + 2);
                grid.Picked += delegate { CloseNow(); };
                grid.CloseRequested += delegate { CloseNow(); };
            }

            public void CloseNow() { if (closing || IsDisposed) return; closing = true; Close(); }

            protected override bool ShowWithoutActivation { get { return false; } }

            protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); CloseNow(); }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                var k = keyData & Keys.KeyCode;
                if ((keyData & (Keys.Control | Keys.Alt)) == 0 && Grid.HandleKey(k)) return true;
                return base.ProcessCmdKey(ref msg, keyData);
            }

            protected override CreateParams CreateParams
            {
                get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }   // CS_DROPSHADOW
            }
        }

        static IntPtr lastOwner; static int lastClosed;

        /// <summary>Opens the popup with its top-left under <paramref name="at"/> (in <paramref name="owner"/>'s client coordinates).
        /// Does nothing if the same owner's popup was closed a moment ago by this very click.</summary>
        public static void Show(Control owner, Point at, ColourGrid grid, Action onClosed)
        {
            if (owner.IsHandleCreated && lastOwner == owner.Handle && Environment.TickCount - lastClosed < 300) { grid.Dispose(); return; }
            var pop = new PopupForm(grid);
            var pt = owner.PointToScreen(at);
            var wa = Screen.FromControl(owner).WorkingArea;
            int x = Math.Max(wa.Left, Math.Min(pt.X, wa.Right - pop.Width)), y = pt.Y;
            if (y + pop.Height > wa.Bottom) y = Math.Max(wa.Top, owner.PointToScreen(new Point(0, 0)).Y - pop.Height);
            pop.Location = new Point(x, y);
            var ownerHandle = owner.IsHandleCreated ? owner.Handle : IntPtr.Zero;
            pop.FormClosed += delegate
            {
                lastOwner = ownerHandle; lastClosed = Environment.TickCount;
                if (onClosed != null) onClosed();
            };
            var top = owner.FindForm();
            if (top != null) pop.Show(top); else pop.Show();
            grid.Focus();
        }

        /// <summary>Closes the popup hosting <paramref name="grid"/> (no-op when it isn't in one).</summary>
        public static void Dismiss(ColourGrid grid)
        {
            var f = grid.FindForm() as PopupForm;
            if (f != null) f.CloseNow();
        }
    }
}
