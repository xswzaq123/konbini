using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Konbini
{
    /// <summary>A slim, self-painted vertical scrollbar: the track is the host's background, the thumb a rounded pill.
    /// It only shows a position; the owner (<see cref="ScrollHost"/>) moves the real content when <see cref="Scrolled"/> fires.</summary>
    public class SlimScrollBar : Control
    {
        public int Total, Page, Value;
        public int WheelStep = 3;
        /// <summary>The control whose BackColor is the track (decides dark or light thumb colours too).</summary>
        public Control Source;
        public event Action<int> Scrolled;
        bool hover, drag; int dragOff;

        public SlimScrollBar()
        {
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false; Cursor = Cursors.Default;
        }

        public int MaxValue { get { return Math.Max(0, Total - Page); } }
        public bool CanScroll { get { return Page > 0 && Total > Page; } }
        float K { get { return Math.Max(1f, Width / 17f); } }

        public void SetState(int total, int page, int value)
        {
            if (total == Total && page == Page && value == Value) return;
            Total = total; Page = page; Value = Math.Max(0, Math.Min(value, MaxValue));
            Invalidate();
        }

        /// <summary>The thumb's rectangle (empty when nothing scrolls).</summary>
        public Rectangle Thumb
        {
            get
            {
                if (!CanScroll || Height < 8) return Rectangle.Empty;
                float k = K;
                int tw = (int)Math.Round(10 * k), minLen = (int)Math.Round(28 * k), track = Height;
                int len = Math.Min(track, Math.Max(minLen, (int)((long)track * Page / Total)));
                int maxV = MaxValue;
                int top = maxV <= 0 ? 0 : (int)((long)(track - len) * Math.Min(Value, maxV) / maxV);
                return new Rectangle((Width - tw) / 2, top, tw, len);
            }
        }

        bool Dark { get { var c = Source != null ? Source.BackColor : BackColor; return (c.R * 299 + c.G * 587 + c.B * 114) / 1000 < 128; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Source != null ? Source.BackColor : BackColor);
            var t = Thumb;
            if (t.IsEmpty) return;
            bool dark = Dark;
            Color c = drag ? (dark ? Color.FromArgb(0x6a, 0x6a, 0x6a) : Color.FromArgb(0x8e, 0x93, 0x9a))
                    : hover ? (dark ? Color.FromArgb(0x5a, 0x5a, 0x5a) : Color.FromArgb(0xa9, 0xad, 0xb3))
                    : (dark ? Color.FromArgb(0x4a, 0x4a, 0x4a) : Color.FromArgb(0xc4, 0xc7, 0xcc));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Pill(new RectangleF(t.X, t.Y + 1, t.Width, Math.Max(2, t.Height - 2))))
            using (var b = new SolidBrush(c)) g.FillPath(b, path);
        }

        static GraphicsPath Pill(RectangleF r)
        {
            float d = Math.Min(r.Width, r.Height);
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        void Request(int v)
        {
            v = Math.Max(0, Math.Min(v, MaxValue));
            if (v == Value) return;
            Value = v; Invalidate();
            var h = Scrolled; if (h != null) h(v);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !CanScroll) return;
            var t = Thumb;
            if (t.Contains(e.Location)) { drag = true; dragOff = e.Y - t.Top; Invalidate(); }
            else Request(Value + (e.Y < t.Top ? -1 : 1) * Math.Max(1, Page - 1));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag)
            {
                var t = Thumb; int room = Height - t.Height;
                if (room > 0) Request((int)Math.Round((double)MaxValue * (e.Y - dragOff) / room));
            }
            else
            {
                bool h = Thumb.Contains(e.Location);
                if (h != hover) { hover = h; Invalidate(); }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (drag) { drag = false; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hover) { hover = false; Invalidate(); } }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int notches = Math.Max(1, Math.Abs(e.Delta) / 120);
            Request(Value + (e.Delta > 0 ? -1 : 1) * notches * WheelStep);
        }

        /// <summary>Sets the value as if the user dragged there (tests).</summary>
        public void ScrollTo(int v) { Request(v); }
    }

    /// <summary>Replaces a Dock=Fill control in its parent: the control fills this panel, and a <see cref="SlimScrollBar"/> sits over the
    /// native vertical scrollbar's exact rectangle (the bar is a child above the control, so the native one is never seen).
    /// Layout is unchanged: the native bar still takes its usual width, so nothing gets wider and nothing clips.</summary>
    internal sealed class ScrollHost : Panel
    {
        public readonly Control Target;
        public readonly SlimScrollBar Bar;
        readonly Hook hook;
        bool parked; Size parkedSize; DockStyle parkedDock;
        bool syncing;

        [StructLayout(LayoutKind.Sequential)]
        struct SCROLLINFO { public int cbSize, fMask, nMin, nMax; public uint nPage; public int nPos, nTrackPos; }
        [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr h, int bar, ref SCROLLINFO si);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int index);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        public ScrollHost(Control target)
        {
            Target = target; TabStop = false; Margin = target.Margin; BackColor = target.BackColor; Padding = Padding.Empty;
            Bar = new SlimScrollBar { Source = target, Visible = false, Width = SystemInformation.VerticalScrollBarWidth };
            Bar.WheelStep = target is ScrollableControl ? 60 : 3;
            Bar.Scrolled += OnBar;
            hook = new Hook(this);
            Controls.Add(Bar);
            target.BackColorChanged += delegate { BackColor = Target.BackColor; Bar.Invalidate(); };
            target.VisibleChanged += delegate { Reflow(); };
            VisibleChanged += delegate { Reflow(); };
            target.HandleCreated += delegate { hook.Attach(); Sync(); };
            target.Resize += delegate { Sync(); };
            target.Layout += delegate { Sync(); };
            var sc = target as ScrollableControl;
            if (sc != null) sc.Scroll += delegate { Sync(); };
        }

        public void Adopt()
        {
            Target.Dock = DockStyle.Fill;
            Controls.Add(Target);
            hook.Attach();
            Reflow();
            Sync();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            int w = SystemInformation.VerticalScrollBarWidth;
            Bar.SetBounds(ClientSize.Width - w, 0, w, ClientSize.Height);
        }

        /// <summary>While the target is hidden (e.g. the search hits replace the tree), the host steps out of the dock layout.</summary>
        void Reflow()
        {
            if (IsDisposed || Parent == null) return;
            bool hide = Visible && !Target.Visible;
            if (hide && !parked) { parked = true; parkedSize = Size; parkedDock = Dock; Dock = DockStyle.None; Anchor = AnchorStyles.Top | AnchorStyles.Left; SetBounds(-30000, -30000, parkedSize.Width, parkedSize.Height); }
            else if (!hide && parked) { parked = false; Dock = parkedDock; }
            if (!hide) Sync();
        }

        public void Retheme() { BackColor = Target.BackColor; Bar.Invalidate(); Sync(); }

        /// <summary>Reads the real scroll position and reflects it on the slim bar (shown only when the control has a native bar).</summary>
        public void Sync()
        {
            if (syncing || IsDisposed || Disposing || Target.IsDisposed || Target.Disposing || !Target.IsHandleCreated) return;
            syncing = true;
            try
            {
                IntPtr h = Target.Handle;
                bool has = (GetWindowLong(h, -16) & 0x200000) != 0 && Target.Visible && !parked;
                if (!has) { if (Bar.Visible) Bar.Visible = false; return; }
                var si = new SCROLLINFO(); si.cbSize = Marshal.SizeOf(typeof(SCROLLINFO)); si.fMask = 7;
                if (!GetScrollInfo(h, 1, ref si)) { if (Bar.Visible) Bar.Visible = false; return; }
                Bar.SetState(si.nMax - si.nMin + 1, (int)si.nPage, si.nPos - si.nMin);
                if (!Bar.Visible) { Bar.Visible = true; }
                if (Controls.GetChildIndex(Bar) != 0) Controls.SetChildIndex(Bar, 0);   // SetState repaints the bar only when its state changed
            }
            finally { syncing = false; }
        }

        void OnBar(int v)
        {
            var t = Target;
            var sc = t as ScrollableControl;
            if (sc != null) sc.AutoScrollPosition = new Point(-sc.AutoScrollPosition.X, v);
            else if (t is ListBox) ((ListBox)t).TopIndex = v;
            else if (t is TextBoxBase)
            {
                int first = (int)SendMessage(t.Handle, 0xCE /*EM_GETFIRSTVISIBLELINE*/, IntPtr.Zero, IntPtr.Zero);
                SendMessage(t.Handle, 0xB6 /*EM_LINESCROLL*/, IntPtr.Zero, (IntPtr)(v - first));
            }
            else if (t is TreeView)
            {
                var tv = (TreeView)t; TreeNode n = tv.Nodes.Count > 0 ? tv.Nodes[0] : null;
                for (int i = 0; i < v && n != null; i++) { var next = n.NextVisibleNode; if (next == null) break; n = next; }
                if (n != null) tv.TopNode = n;
            }
            else if (t is ListView)
            {
                var lv = (ListView)t; int rowH = 1;
                if (lv.View == View.Details && lv.Items.Count > 0) rowH = Math.Max(1, lv.Items[0].Bounds.Height);
                int cur = lv.View == View.Details && lv.TopItem != null ? lv.TopItem.Index : 0;
                int delta = lv.View == View.Details ? (v - cur) * rowH : v - ScrollPosNative();
                SendMessage(lv.Handle, 0x1014 /*LVM_SCROLL*/, IntPtr.Zero, (IntPtr)delta);
            }
            else SendMessage(t.Handle, 0x115, (IntPtr)(1 | ((v & 0xFFFF) << 16)), IntPtr.Zero);
            Sync();
        }

        int ScrollPosNative()
        {
            var si = new SCROLLINFO(); si.cbSize = Marshal.SizeOf(typeof(SCROLLINFO)); si.fMask = 4;
            GetScrollInfo(Target.Handle, 1, ref si); return si.nPos;
        }

        protected override void Dispose(bool disposing) { if (disposing) { try { hook.Detach(); } catch { } } base.Dispose(disposing); }

        /// <summary>Watches the target's window messages that can change its scroll position or range.</summary>
        sealed class Hook : NativeWindow
        {
            readonly ScrollHost host;
            public Hook(ScrollHost h) { host = h; }
            public void Attach()
            {
                var t = host.Target;
                if (!t.IsHandleCreated || Handle != IntPtr.Zero) return;
                AssignHandle(t.Handle);
            }
            public void Detach() { if (Handle != IntPtr.Zero) ReleaseHandle(); }
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (host.IsDisposed || host.Disposing || host.Target.IsDisposed || host.Target.Disposing) { if (m.Msg == 0x82 /*WM_NCDESTROY*/) Detach(); return; }
                int s = m.Msg;
                if (s == 0x0F || s == 0x85 || s == 0x115 || s == 0x20A || s == 0x100 || s == 0x101 || s == 0x102 || s == 0x05 || s == 0x7D || s == 0x202 || s == 0x0C
                    || (s >= 0x180 && s <= 0x1A5) || (s >= 0x1100 && s <= 0x1160) || (s >= 0xB0 && s <= 0xD2))
                    host.Sync();
            }
        }
    }

    /// <summary>Entry point behind <see cref="Theme.SlimScroll"/>.</summary>
    public static class SlimScrolling
    {
        static readonly ConditionalWeakTable<Control, ScrollHost> map = new ConditionalWeakTable<Control, ScrollHost>();
        public static string LastError;
        static readonly List<Control> pending = new List<Control>();

        /// <summary>True when a slim bar can take over this control (Dock=Fill, not auto-sized, already in a parent).</summary>
        public static bool Eligible(Control t)
        {
            if (t == null || t.IsDisposed || t.Dock != DockStyle.Fill || (t.AutoSize && !(t is TextBoxBase)) || t.Parent == null) return false;
            var tb = t as TextBox;
            if (tb != null && (!tb.Multiline || (tb.ScrollBars != ScrollBars.Vertical && tb.ScrollBars != ScrollBars.Both))) return false;
            return true;
        }

        /// <summary>Queues the swap (done when the app is idle, never while a parent's control list is being walked). False if not eligible.</summary>
        public static bool Attach(Control t, bool waitForParent = false)
        {
            ScrollHost h;
            if (map.TryGetValue(t, out h)) { h.Retheme(); return true; }
            if (t.Parent is ScrollHost) return true;
            if (waitForParent && t.Parent == null && !t.IsDisposed && t.Dock == DockStyle.Fill)
            {   // not in a parent yet (e.g. the sidebar list): try again once it is
                EventHandler again = null;
                again = delegate { if (t.Parent == null) return; t.ParentChanged -= again; Attach(t, true); };
                t.ParentChanged += again;
                return true;
            }
            if (!Eligible(t)) return false;
            lock (pending) { if (pending.Contains(t)) return true; pending.Add(t); }
            var ctx = SynchronizationContext.Current;
            if (ctx is WindowsFormsSynchronizationContext) ctx.Post(delegate { Flush(t); }, null);
            return true;
        }

        /// <summary>Controls whose window must never be recreated once they have one (drag-drop registration is lost, and lists flicker).</summary>
        static bool FragileHandle(Control t) { return t.IsHandleCreated && (t is ListBox || t is TreeView || t is ListView || t.AllowDrop); }

        /// <summary>Wraps the control right now if it has no window yet (call after adding it to its parent, before the form is shown), so its handle
        /// is created once, inside the host. Otherwise behaves like <see cref="Attach"/>.</summary>
        public static bool AttachNow(Control t)
        {
            if (t.IsHandleCreated || !Eligible(t)) return Attach(t);
            ScrollHost h;
            if (map.TryGetValue(t, out h) || t.Parent is ScrollHost) return true;
            lock (pending) { if (!pending.Contains(t)) pending.Add(t); }
            Flush(t);
            return true;
        }

        /// <summary>Does every queued swap now (tests use this instead of waiting for the message loop).</summary>
        public static void Flush()
        {
            Control[] all; lock (pending) all = pending.ToArray();
            foreach (var c in all) Flush(c);
        }

        static void Flush(Control t)
        {
            lock (pending) { if (!pending.Remove(t)) return; }
            ScrollHost existing;
            if (map.TryGetValue(t, out existing) || !Eligible(t) || t.Parent is ScrollHost) return;
            if (FragileHandle(t)) { Theme.NativeScrollbar(t); return; }   // re-parenting would recreate its window
            var p = t.Parent;
            var tlp = p as TableLayoutPanel; var flow = p as FlowLayoutPanel;
            int idx = p.Controls.GetChildIndex(t);
            TableLayoutPanelCellPosition cell = tlp != null ? tlp.GetPositionFromControl(t) : new TableLayoutPanelCellPosition(0, 0);
            int cs = tlp != null ? tlp.GetColumnSpan(t) : 1, rs = tlp != null ? tlp.GetRowSpan(t) : 1;
            bool brk = flow != null && flow.GetFlowBreak(t);
            var host = new ScrollHost(t) { Dock = DockStyle.Fill, TabIndex = t.TabIndex, Bounds = t.Bounds };
            map.Add(t, host);
            p.SuspendLayout();
            try
            {
                // Move the target into the host while the host already has a window: re-parenting between two live windows keeps the
                // target's handle (a parent without a handle would destroy and recreate it, leaking GDI/USER objects and racing the hook).
                if (p.IsHandleCreated && t.IsHandleCreated) { var hh = host.Handle; }
                host.Adopt();
                if (tlp != null) { tlp.Controls.Add(host, cell.Column, cell.Row); tlp.SetColumnSpan(host, cs); tlp.SetRowSpan(host, rs); }
                else p.Controls.Add(host);
                if (flow != null && brk) flow.SetFlowBreak(host, true);
                p.Controls.SetChildIndex(host, Math.Min(idx, p.Controls.Count - 1));
                host.Sync();
            }
            catch (Exception ex) { LastError = ex.ToString(); }   // never rethrow: a failed swap just leaves the native bar
            finally { p.ResumeLayout(true); }
        }

        /// <summary>The slim bar for a control that has been given one (after <see cref="Flush()"/>), else null.</summary>
        public static SlimScrollBar BarFor(Control t)
        {
            ScrollHost h; return map.TryGetValue(t, out h) ? h.Bar : null;
        }

        /// <summary>The panel that now holds the control (null if it has none).</summary>
        public static Control HostFor(Control t)
        {
            ScrollHost h; return map.TryGetValue(t, out h) ? h : null;
        }
    }
}
