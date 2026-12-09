using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Konbini.Colours
{
    /// <summary>Themed replacement for the Windows ColorDialog (which can't be dark).</summary>
    public class ColourDialog : ThemedForm
    {
        public static Color? Pick(IWin32Window owner, Color? start)
        {
            using (var d = new ColourDialog(start))
            {
                if (d.ShowDialog(owner) != DialogResult.OK) return null;
                d.SaveRecent();
                return d.Current;
            }
        }

        static readonly Color[] Presets = {
            Color.White, Color.FromArgb(200, 200, 200), Color.FromArgb(120, 120, 120), Color.Black,
            Color.FromArgb(239, 68, 68), Color.FromArgb(249, 115, 22), Color.FromArgb(234, 179, 8), Color.FromArgb(34, 197, 94),
            Color.FromArgb(20, 184, 166), Color.FromArgb(59, 130, 246), Color.FromArgb(139, 92, 246), Color.FromArgb(236, 72, 153) };

        double h, s = 1, v = 1;
        readonly Color old;
        readonly float k;
        readonly PictureBox sv, hue, oldBox, newBox;
        readonly TextBox hex;
        readonly SwatchRow presets, recent;
        Bitmap svBmp, hueBmp; double svBmpHue = -1;
        bool setting, dragSv, dragHue;

        public Color Current { get { return FromHsv(h, s, v); } }

        /// <summary>Test hook: what typing this into the hex box does.</summary>
        public bool SetText(string text) { hex.Text = text; return ColourUtil.Parse(text).HasValue; }

        public ColourDialog(Color? start)
        {
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            old = start ?? Color.White;
            double hh, ss, vv; ColourUtil.ToHsv(old, out hh, out ss, out vv); h = hh; s = ss; v = vv;
            Text = "Choose a colour"; Font = Theme.Body; BackColor = Theme.Bg; ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent; KeyPreview = true;

            int pad = S(16), w = S(240), ht = S(190), hw = S(24), gap = S(12), side = S(88);
            sv = new PictureBox { Location = new Point(pad, pad), Size = new Size(w, ht), Cursor = Cursors.Cross };
            hue = new PictureBox { Location = new Point(pad + w + gap, pad), Size = new Size(hw, ht), Cursor = Cursors.HSplit };
            int px = pad + w + gap + hw + gap;
            oldBox = new PictureBox { Location = new Point(px, pad), Size = new Size(side, S(40)) };
            newBox = new PictureBox { Location = new Point(px, pad + S(40)), Size = new Size(side, S(40)) };
            var lbl = Theme.MutedLabel("Old / New"); lbl.AutoSize = true; lbl.Location = new Point(px, pad + S(86));
            int y2 = pad + ht + S(14);
            hex = new TextBox { Location = new Point(pad, y2), Width = S(150), Font = Theme.Body };
            var eye = Theme.SecondaryButton("Eyedropper"); eye.Size = new Size(S(110), hex.Height + S(2)); eye.Location = new Point(pad + S(162), y2 - 1);
            presets = new SwatchRow(Presets, k) { Location = new Point(pad, y2 + S(40)), Size = new Size(S(340), S(26)) };
            recent = new SwatchRow(LoadRecent().Take(8).ToArray(), k) { Location = new Point(pad, y2 + S(72)), Size = new Size(S(340), S(26)) };
            var ok = Theme.PrimaryButton("OK"); ok.Size = new Size(S(84), S(32)); ok.DialogResult = DialogResult.OK;
            var cancel = Theme.SecondaryButton("Cancel"); cancel.Size = new Size(S(84), S(32)); cancel.DialogResult = DialogResult.Cancel;
            int by = y2 + S(112);
            ok.Location = new Point(pad + w + gap + hw + gap + side - S(84) * 2 - S(8), by); cancel.Location = new Point(ok.Right + S(8), by);
            ClientSize = new Size(px + side + pad, by + S(32) + pad);
            AcceptButton = ok; CancelButton = cancel;
            Controls.AddRange(new Control[] { sv, hue, oldBox, newBox, lbl, hex, eye, presets, recent, ok, cancel });
            Theme.Apply(this);
            BackColor = Theme.Bg;

            sv.Paint += PaintSv; hue.Paint += PaintHue; oldBox.Paint += delegate(object o, PaintEventArgs e) { e.Graphics.Clear(old); };
            newBox.Paint += delegate(object o, PaintEventArgs e) { e.Graphics.Clear(Current); };
            sv.MouseDown += delegate(object o, MouseEventArgs e) { dragSv = true; MoveSv(e); };
            sv.MouseMove += delegate(object o, MouseEventArgs e) { if (dragSv) MoveSv(e); };
            sv.MouseUp += delegate { dragSv = false; };
            hue.MouseDown += delegate(object o, MouseEventArgs e) { dragHue = true; MoveHue(e); };
            hue.MouseMove += delegate(object o, MouseEventArgs e) { if (dragHue) MoveHue(e); };
            hue.MouseUp += delegate { dragHue = false; };
            oldBox.Click += delegate { SetColour(old); };
            hex.TextChanged += delegate
            {
                if (setting) return;
                var c = ColourUtil.Parse(hex.Text);
                if (c.HasValue) SetColour(c.Value, true);
            };
            presets.Picked += delegate(Color c) { SetColour(c); };
            recent.Picked += delegate(Color c) { SetColour(c); };
            eye.Click += delegate { var c = ScreenEyedropper.Pick(this); if (c.HasValue) SetColour(c.Value); };
            SyncHex();
        }

        int S(int x) { return (int)Math.Round(x * k); }

        void SetColour(Color c) { SetColour(c, false); }
        void SetColour(Color c, bool fromHex)
        {
            double hh, ss, vv; ColourUtil.ToHsv(c, out hh, out ss, out vv);
            if (ss > 1e-9 && vv > 1e-9) h = hh;      // greys and black keep the current hue
            s = ss; v = vv;
            if (!fromHex) SyncHex();
            sv.Invalidate(); hue.Invalidate(); newBox.Invalidate();
        }

        void SyncHex() { setting = true; try { hex.Text = ColourUtil.Hex(Current); } finally { setting = false; } }

        void MoveSv(MouseEventArgs e)
        {
            s = Math.Max(0, Math.Min(1, e.X / (double)(sv.Width - 1)));
            v = 1 - Math.Max(0, Math.Min(1, e.Y / (double)(sv.Height - 1)));
            SyncHex(); sv.Invalidate(); newBox.Invalidate();
        }

        void MoveHue(MouseEventArgs e)
        {
            h = Math.Max(0, Math.Min(359.99, e.Y / (double)(hue.Height - 1) * 360));
            SyncHex(); sv.Invalidate(); hue.Invalidate(); newBox.Invalidate();
        }

        void PaintSv(object o, PaintEventArgs e)
        {
            if (svBmp == null || svBmp.Width != sv.Width || svBmp.Height != sv.Height || svBmpHue != h)
            {
                if (svBmp != null) svBmp.Dispose();
                svBmp = new Bitmap(sv.Width, sv.Height, PixelFormat.Format32bppRgb); svBmpHue = h;
                var bd = svBmp.LockBits(new Rectangle(0, 0, svBmp.Width, svBmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                var row = new int[bd.Width];
                for (int y = 0; y < bd.Height; y++)
                {
                    for (int x = 0; x < bd.Width; x++) row[x] = FromHsv(h, x / (double)(bd.Width - 1), 1 - y / (double)(bd.Height - 1)).ToArgb();
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, (IntPtr)((long)bd.Scan0 + (long)y * bd.Stride), row.Length);
                }
                svBmp.UnlockBits(bd);
            }
            var g = e.Graphics; g.DrawImageUnscaled(svBmp, 0, 0);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = (float)(s * (sv.Width - 1)), cy = (float)((1 - v) * (sv.Height - 1)), r = 6 * k;
            using (var p = new Pen(Color.Black, 2f * k)) g.DrawEllipse(p, cx - r, cy - r, 2 * r, 2 * r);
            using (var p = new Pen(Color.White, 1.2f * k)) g.DrawEllipse(p, cx - r, cy - r, 2 * r, 2 * r);
        }

        void PaintHue(object o, PaintEventArgs e)
        {
            if (hueBmp == null || hueBmp.Height != hue.Height)
            {
                if (hueBmp != null) hueBmp.Dispose();
                hueBmp = new Bitmap(1, hue.Height);
                for (int y = 0; y < hue.Height; y++) hueBmp.SetPixel(0, y, FromHsv(y / (double)(hue.Height - 1) * 360, 1, 1));
            }
            var g = e.Graphics; g.DrawImage(hueBmp, 0, 0, hue.Width, hue.Height);
            float my = (float)(h / 360 * (hue.Height - 1));
            using (var p = new Pen(Color.Black, 3f * k)) g.DrawRectangle(p, 1, my - 3 * k, hue.Width - 3, 6 * k);
            using (var p = new Pen(Color.White, 1.5f * k)) g.DrawRectangle(p, 1, my - 3 * k, hue.Width - 3, 6 * k);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (svBmp != null) svBmp.Dispose();
            if (hueBmp != null) hueBmp.Dispose();
            base.OnFormClosed(e);
        }

        public static Color FromHsv(double h, double s, double v)
        {
            h = ((h % 360) + 360) % 360;
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c, r, g, b;
            if (h < 60) { r = c; g = x; b = 0; } else if (h < 120) { r = x; g = c; b = 0; } else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; } else if (h < 300) { r = x; g = 0; b = c; } else { r = c; g = 0; b = x; }
            Func<double, int> B = t => Math.Max(0, Math.Min(255, (int)Math.Round((t + m) * 255)));
            return Color.FromArgb(B(r), B(g), B(b));
        }

        /// <summary>The recently picked colours (newest first), for quick-pick grids.</summary>
        public static List<Color> RecentColours() { return LoadRecent(); }

        static List<Color> LoadRecent()
        {
            var list = new List<Color>();
            try
            {
                string f = ColourPickerView.RecentFile;
                if (File.Exists(f)) foreach (var line in File.ReadAllLines(f)) { var c = ColourUtil.Parse(line); if (c.HasValue) list.Add(c.Value); }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        void SaveRecent()
        {
            try
            {
                var list = LoadRecent(); var c = Current;
                list.RemoveAll(x => x.ToArgb() == c.ToArgb()); list.Insert(0, c);
                if (list.Count > 24) list.RemoveRange(24, list.Count - 24);
                Directory.CreateDirectory(Path.GetDirectoryName(ColourPickerView.RecentFile));
                File.WriteAllLines(ColourPickerView.RecentFile, list.Select(ColourUtil.Hex).ToArray(), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        class SwatchRow : Control
        {
            readonly Color[] colours; readonly float k;
            public event Action<Color> Picked;
            public SwatchRow(Color[] c, float scale) { colours = c; k = scale; DoubleBuffered = true; Cursor = Cursors.Hand; ResizeRedraw = true; }
            Rectangle Cell(int i)
            {
                // one even row: the swatches share the full width, so none wraps or is cut off
                int n = Math.Max(1, colours.Length), gp = Math.Max(2, (int)(4 * k));
                int sz = Math.Max(8, Math.Min((int)(28 * k), (Width - (n - 1) * gp) / n));
                return new Rectangle(i * (sz + gp), 0, sz, sz);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Theme.Bg);
                for (int i = 0; i < colours.Length; i++)
                {
                    var r = Cell(i);
                    using (var b = new SolidBrush(colours[i])) e.Graphics.FillRectangle(b, r);
                    using (var p = new Pen(Theme.Border)) e.Graphics.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1);
                }
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                for (int i = 0; i < colours.Length; i++) if (Cell(i).Contains(e.Location) && Picked != null) Picked(colours[i]);
            }
        }
    }
}
