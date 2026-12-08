using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Konbini
{
    /// <summary>The segmented "Tools | Notes" switch at the top of the sidebar. Self-painted, so it suits the dark sidebar.</summary>
    public class WorkspaceSwitch : Control
    {
        bool notes; int hover = -1;
        public event EventHandler Picked;

        public WorkspaceSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            Padding = new Padding(0, 4, 0, 8);
            AccessibleRole = AccessibleRole.PageTabList;
        }

        public bool NotesSelected { get { return notes; } set { if (notes != value) { notes = value; Invalidate(); } } }

        Rectangle Track { get { return new Rectangle(0, Padding.Top, Width - 1, Height - Padding.Vertical - 1); } }
        Rectangle Half(int i) { var t = Track; int w = t.Width / 2; return new Rectangle(t.X + i * w, t.Y, i == 0 ? w : t.Width - w, t.Height); }
        int At(Point p) { return Track.Contains(p) ? (p.X < Track.X + Track.Width / 2 ? 0 : 1) : -1; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Sidebar);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = Theme.RoundRect(Track, 8)) using (var b = new SolidBrush(Theme.SidebarInput)) g.FillPath(b, p);
            string[] names = { "Tools", "Notes" };
            for (int i = 0; i < 2; i++)
            {
                var r = Half(i); r.Inflate(-3, -3);
                bool sel = (i == 1) == notes;
                if (sel || hover == i)
                    using (var p = Theme.RoundRect(r, 6)) using (var b = new SolidBrush(sel ? Theme.SidebarSel : Color.FromArgb(40, Theme.SidebarSel))) g.FillPath(b, p);
                TextRenderer.DrawText(g, names[i], sel ? Theme.Bold : Theme.Body, r, sel ? Color.White : Theme.SidebarMuted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = At(e.Location); if (h != hover) { hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; Invalidate(); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = At(e.Location);
            if (i < 0 || (i == 1) == notes) return;
            notes = i == 1; Invalidate();
            var h = Picked; if (h != null) h(this, EventArgs.Empty);
        }
    }
}
