using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Konbini.Notes
{
    public enum InspectorMode { Insert, Properties }

    /// <summary>The Notes page's right-hand inspector: a header (title and a close button) over one of two views. <b>Insert</b> is the block
    /// gallery; <b>Properties</b> is the selected block's fields (<see cref="BlockPane"/>). The workspace docks it (or overlays it on a narrow page).</summary>
    public class InspectorPanel : Panel
    {
        public const int MinWidth = 240, MaxWidth = 480;

        /// <summary>The × was clicked.</summary>
        public event Action CloseClicked;

        public readonly BlockGalleryView Gallery;
        public readonly BlockPane Pane;
        readonly Label title;
        readonly CloseButton close;
        InspectorMode mode = InspectorMode.Insert;

        public InspectorPanel(BlockPane pane)
        {
            Visible = false; Tag = "inspector";
            Padding = new Padding(1, 0, 0, 0);
            Pane = pane; Gallery = new BlockGalleryView();
            var header = new Panel { Dock = DockStyle.Top, Height = Theme.ControlHeight + Theme.Space(1), Padding = new Padding(Theme.Space(3), 0, Theme.Space(1), 0) };
            title = new Label { Dock = DockStyle.Fill, Font = Theme.Bold, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            close = new CloseButton { Dock = DockStyle.Right, Width = Theme.ControlHeight };
            close.Click += delegate { var h = CloseClicked; if (h != null) h(); };
            Theme.Tip().SetToolTip(close, "Close (Esc)");
            header.Controls.Add(title); header.Controls.Add(close);
            var body = new Panel { Dock = DockStyle.Fill };
            pane.Dock = DockStyle.Fill; pane.Width = 100;
            body.Controls.Add(pane); body.Controls.Add(Gallery);
            Controls.Add(body); Controls.Add(header);
            SetMode(InspectorMode.Insert);
        }

        public InspectorMode Mode { get { return mode; } }

        /// <summary>The header's title. For tests.</summary>
        public string TitleText { get { return title.Text; } }

        public void SetMode(InspectorMode m)
        {
            mode = m;
            if (m == InspectorMode.Insert)
            {
                Pane.Visible = false; Gallery.Visible = true;
                title.Text = "Insert a block";
            }
            else
            {
                Gallery.Visible = false;
                if (Pane.Data != null) Pane.Visible = true;
                title.Text = "Block properties";
            }
        }

        /// <summary>Width to use for a given saved width (at 100% text size): scaled, then kept within the limits.</summary>
        public static int ScaledWidth(int saved) { return Math.Max(Theme.Px(MinWidth), Math.Min(Theme.Px(MaxWidth), Theme.Px(saved))); }

        /// <summary>The inverse of <see cref="ScaledWidth"/>: a width in pixels as the unscaled value to save.</summary>
        public static int UnscaledWidth(int px)
        {
            int v = (int)Math.Round(px * 100.0 / Math.Max(50, Settings.TextScale));
            return Math.Max(MinWidth, Math.Min(MaxWidth, v));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(Theme.Border)) e.Graphics.DrawLine(p, 0, 0, 0, Height);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) { BackColor = Theme.Bg; Invalidate(); }
        }

        sealed class CloseButton : Control
        {
            bool hot;
            public CloseButton()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.Hand; AccessibleName = "Close"; AccessibleRole = AccessibleRole.PushButton;
            }
            protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int s = Math.Min(Width, Height) - Theme.Px(8);
                var r = new RectangleF((Width - s) / 2f, (Height - s) / 2f, s, s);
                if (hot) using (var path = Theme.RoundRect(r, Theme.Px(5))) using (var br = new SolidBrush(Theme.Hover)) g.FillPath(br, path);
                float m = s * 0.3f;
                using (var p = new Pen(hot ? Theme.Text : Theme.Muted, Math.Max(1.6f, Theme.Px(2) * 0.8f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.DrawLine(p, r.Left + m, r.Top + m, r.Right - m, r.Bottom - m);
                    g.DrawLine(p, r.Right - m, r.Top + m, r.Left + m, r.Bottom - m);
                }
            }
            protected override bool IsInputKey(Keys k) { return false; }
        }
    }

    /// <summary>A thin vertical divider between the editor and the inspector; drawn from the theme so it follows light/dark.</summary>
    public sealed class InspectorSplitter : Splitter
    {
        public InspectorSplitter() { Dock = DockStyle.Right; Width = Theme.Px(5); Cursor = Cursors.VSplit; Visible = false; TabStop = false; }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
        }
    }
}
