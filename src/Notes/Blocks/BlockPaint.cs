using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Konbini.Notes
{
    /// <summary>What the native painter needs to know about the page: fonts, colours, scale and how to fetch pictures.</summary>
    public sealed class RenderEnv : IDisposable
    {
        public string Family = "Segoe UI";
        public float BaseSize = 11f;            // points; 1em
        public Color Text = Color.Black, Page = Color.White, Accent = Color.FromArgb(37, 99, 235);
        public float Scale = 1f;
        public Func<string, Bitmap> Image;      // vault-relative path -> picture (null = not found)
        readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        public int S(int v) { return (int)Math.Round(v * Scale); }

        public string Key { get { return KeyOf(Family, BaseSize, Text, Page, Accent, Scale); } }
        public static string KeyOf(string family, float size, Color text, Color page, Color accent, float scale)
        {
            return family + "|" + size + "|" + text.ToArgb() + "|" + page.ToArgb() + "|" + accent.ToArgb() + "|" + scale;
        }

        public Font FontFor(RNode n)
        {
            string fam = n.Symbol ? "Segoe UI Symbol" : n.Mono ? "Consolas" : Family;
            var fs = FontStyle.Regular;
            if (n.Bold) fs |= FontStyle.Bold;
            if (n.Italic) fs |= FontStyle.Italic;
            if (n.Href != null) fs |= FontStyle.Underline;
            string key = fam + "|" + n.Size + "|" + (int)fs;
            Font f;
            if (!fonts.TryGetValue(key, out f))
            {
                try { f = new Font(fam, BaseSize * n.Size, fs); } catch (ArgumentException) { f = new Font("Segoe UI", BaseSize * n.Size, fs); }
                fonts[key] = f;
            }
            return f;
        }

        public void Dispose() { foreach (var f in fonts.Values) f.Dispose(); fonts.Clear(); }
    }

    /// <summary>Lays out and paints a block's picture (<see cref="RNode"/> tree) with GDI+ and TextRenderer. Rectangles are
    /// relative to the parent, so a tree can be laid out once and painted anywhere.</summary>
    public static class BlockPaint
    {
        static readonly Bitmap mbmp = new Bitmap(1, 1);
        static readonly Graphics mg = Graphics.FromImage(mbmp);
        const TextFormatFlags Flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.Left;

        static int W(string s, Font f)
        {
            if (s.Length == 0) return 0;
            int trail = s.Length - s.TrimEnd(' ').Length;
            int w = s.Length > trail ? TextRenderer.MeasureText(mg, s.Substring(0, s.Length - trail), f, new Size(int.MaxValue, int.MaxValue), Flags).Width : 0;
            if (trail > 0) w += trail * Math.Max(1, TextRenderer.MeasureText(mg, "a a", f, Size.Empty, Flags).Width - TextRenderer.MeasureText(mg, "aa", f, Size.Empty, Flags).Width);
            return w;
        }

        static int LineH(Font f) { return (int)Math.Round(f.Height * 1.12); }

        static List<string> Wrap(string text, Font f, int width)
        {
            var res = new List<string>();
            foreach (var para in text.Split('\n'))
            {
                if (para.Length == 0) { res.Add(""); continue; }
                string line = "";
                foreach (var word in para.Split(' '))
                {
                    string cand = line.Length == 0 ? word : line + " " + word;
                    if (W(cand, f) <= width) { line = cand; continue; }
                    if (line.Length > 0) { res.Add(line); line = ""; }
                    string rest = word;
                    while (rest.Length > 1 && W(rest, f) > width)
                    {
                        int k = 1;
                        while (k < rest.Length - 1 && W(rest.Substring(0, k + 1), f) <= width) k++;
                        res.Add(rest.Substring(0, k)); rest = rest.Substring(k);
                    }
                    line = rest;
                }
                res.Add(line);
            }
            return res;
        }

        // ================= layout =================

        /// <summary>The width the node would take on one line (used for buttons, badges and other shrink-to-fit boxes).</summary>
        public static int Intrinsic(RNode n, RenderEnv e)
        {
            if (n.K == "text")
            {
                var f = e.FontFor(n); int m = 0;
                foreach (var l in n.Text.Split('\n')) m = Math.Max(m, W(l, f));
                return m + 1;
            }
            if (n.K != "box") return e.S(100);
            int inner = 0, gap = e.S(n.Gap);
            for (int i = 0; i < n.Kids.Count; i++)
            {
                int w = Intrinsic(n.Kids[i], e);
                inner = n.Flow ? inner + w + (i > 0 ? gap : 0) : Math.Max(inner, w);
            }
            return inner + e.S(n.PadX) * 2 + (n.HasSide('l') ? e.S(n.BorderW) : 0) + (n.HasSide('r') ? e.S(n.BorderW) : 0) + e.S(n.BarW);
        }

        static int Offset(string self, int room) { return room <= 0 ? 0 : self == "center" ? room / 2 : self == "right" ? room : 0; }

        /// <summary>Sizes the node for the given width (sets R.Width and R.Height; the parent sets R.X and R.Y). Returns the height.</summary>
        public static int Layout(RNode n, int w, RenderEnv e)
        {
            switch (n.K)
            {
                case "text":
                    {
                        var f = e.FontFor(n);
                        n.Lines = Wrap(n.Text, f, Math.Max(10, w));
                        n.R.Size = new Size(w, Math.Max(1, n.Lines.Count) * LineH(f));
                        return n.R.Height;
                    }
                case "img":
                    {
                        var bmp = n.Src != null && e.Image != null && BlockHtml.SafeImage(n.Src) != null ? e.Image(BlockHtml.SafeImage(n.Src)) : null;
                        int h = bmp != null ? (int)Math.Round(w * (double)bmp.Height / Math.Max(1, bmp.Width)) : e.S(120);
                        n.R.Size = new Size(w, Math.Max(1, h));
                        return n.R.Height;
                    }
                case "rule":
                    n.R.Size = new Size(w, e.S(n.Style == "thick" ? 4 : n.Style == "dotted" ? 3 : n.Style == "gradient" ? 2 : n.Style == "dashed" ? 2 : 1));
                    return n.R.Height;
                case "bar":
                    n.R.Size = new Size(w, e.S(10));
                    return n.R.Height;
            }
            int bl = n.HasSide('l') ? e.S(n.BorderW) : 0, br = n.HasSide('r') ? e.S(n.BorderW) : 0, bt = n.HasSide('t') ? e.S(n.BorderW) : 0, bb = n.HasSide('b') ? e.S(n.BorderW) : 0;
            int padX = e.S(n.PadX), padY = e.S(n.PadY), gap = e.S(n.Gap);
            int left = bl + e.S(n.BarW) + padX, right = br + padX;
            int cw = Math.Max(20, w - left - right);
            int y = bt + padY;
            var kids = n.Kids;
            if (n.Cols > 0)
            {
                int minW = e.S(n.MinColW);
                int cols = Math.Max(1, Math.Min(n.Cols, (cw + gap) / (minW + gap)));
                int cell = (cw - (cols - 1) * gap) / cols;
                for (int i = 0; i < kids.Count; i += cols)
                {
                    int rowH = 0, cnt = Math.Min(cols, kids.Count - i);
                    for (int j = 0; j < cnt; j++)
                    {
                        var k = kids[i + j];
                        rowH = Math.Max(rowH, Layout(k, cell, e));
                        k.R.X = left + j * (cell + gap); k.R.Y = y;
                    }
                    for (int j = 0; j < cnt; j++) if (kids[i + j].K == "box") kids[i + j].R.Height = rowH;
                    y += rowH + (i + cols < kids.Count ? gap : 0);
                }
            }
            else if (n.Flow)
            {
                var line = new List<RNode>(); int lineW = 0;
                Action flush = () =>
                {
                    if (line.Count == 0) return;
                    int lh = 0, sum = 0; foreach (var k in line) { lh = Math.Max(lh, k.R.Height); sum += k.R.Width; }
                    int total = sum + gap * (line.Count - 1), x = 0, extra = 0;
                    if (n.Justify == "center") x = (cw - total) / 2;
                    else if (n.Justify == "right") x = cw - total;
                    else if (n.Justify == "between" && line.Count > 1) extra = (cw - sum) / (line.Count - 1) - gap;
                    foreach (var k in line) { k.R.X = left + Math.Max(0, x); k.R.Y = y + (lh - k.R.Height) / 2; x += k.R.Width + gap + extra; }
                    y += lh; line.Clear(); lineW = 0;
                };
                foreach (var k in kids)
                {
                    int kw = Math.Min(cw, Intrinsic(k, e));
                    Layout(k, kw, e);
                    if (line.Count > 0 && lineW + gap + kw > cw) { flush(); y += gap; }
                    lineW += (line.Count > 0 ? gap : 0) + kw; line.Add(k);
                }
                flush();
            }
            else
            {
                for (int i = 0; i < kids.Count; i++)
                {
                    var k = kids[i];
                    int kw = cw;
                    if (k.Fit) kw = Math.Min(cw, Intrinsic(k, e));
                    else if (k.K == "img") kw = Math.Max(10, cw * k.WidthPct / 100);
                    int h = Layout(k, kw, e);
                    k.R.X = left + ((k.Fit || k.K == "img") ? Offset(k.Self, cw - kw) : 0); k.R.Y = y;
                    y += h + (i < kids.Count - 1 ? gap : 0);
                }
            }
            n.R.Size = new Size(w, y + bb + padY);
            return n.R.Height;
        }

        // ================= painting =================

        static Color Fade(Color fg, Color under, float t) { return t >= 1f ? fg : Pal.Mix(under, fg, Math.Max(0f, t)); }

        static GraphicsPath Round(Rectangle r, int rad)
        {
            var p = new GraphicsPath();
            if (rad <= 0) { p.AddRectangle(r); return p; }
            int d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        /// <summary>Paints the tree with its top-left corner at (ox, oy). <paramref name="under"/> is the colour behind it.</summary>
        public static void Paint(Graphics g, RNode n, int ox, int oy, Color under, RenderEnv e)
        {
            int x = ox + n.R.X, y = oy + n.R.Y;
            var r = new Rectangle(x, y, n.R.Width, n.R.Height);
            if (r.Width <= 0 || r.Height <= 0) return;
            switch (n.K)
            {
                case "text":
                    {
                        var f = e.FontFor(n); int lh = LineH(f);
                        var col = Fade(n.Fg ?? e.Text, under, n.Fade);
                        for (int i = 0; n.Lines != null && i < n.Lines.Count; i++)
                        {
                            string l = n.Lines[i]; if (l.Length == 0) continue;
                            int lw = W(l, f), dx = n.Align == "center" ? (r.Width - lw) / 2 : n.Align == "right" ? r.Width - lw : 0;
                            TextRenderer.DrawText(g, l, f, new Point(x + Math.Max(0, dx), y + i * lh + (lh - f.Height) / 2), col, Flags);
                        }
                        return;
                    }
                case "img":
                    {
                        var bmp = n.Src != null && e.Image != null && BlockHtml.SafeImage(n.Src) != null ? e.Image(BlockHtml.SafeImage(n.Src)) : null;
                        int rad = Math.Min(e.S(n.Radius), Math.Min(r.Width, r.Height) / 2);
                        if (bmp == null)
                        {
                            g.SmoothingMode = SmoothingMode.AntiAlias;
                            using (var path = Round(new Rectangle(r.X, r.Y, r.Width - 1, r.Height - 1), e.S(8)))
                            using (var p = new Pen(Pal.Over(under, Pal.Neutral(140))) { DashStyle = DashStyle.Dash }) g.DrawPath(p, path);
                            g.SmoothingMode = SmoothingMode.Default;
                            TextRenderer.DrawText(g, n.Src == null ? "No picture chosen" : "Image not found: " + n.Src, e.FontFor(new RNode { Size = 0.9f }), r, Fade(e.Text, under, 0.6f),
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                            return;
                        }
                        var st = g.Save();
                        g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        if (rad > 0) using (var path = Round(r, rad)) g.SetClip(path, CombineMode.Intersect);
                        g.DrawImage(bmp, r);
                        g.Restore(st);
                        return;
                    }
                case "rule":
                    {
                        var st = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
                        var col = n.Border;
                        if (n.Style == "gradient")
                        {
                            using (var br = new LinearGradientBrush(r, Color.Transparent, Color.Transparent, 0f))
                            {
                                br.InterpolationColors = new ColorBlend { Colors = new[] { Pal.A(col, 0), col, Pal.A(col, 0) }, Positions = new[] { 0f, 0.5f, 1f } };
                                g.FillRectangle(br, r);
                            }
                        }
                        else if (n.Style == "thick") using (var path = Round(r, r.Height / 2)) using (var br = new SolidBrush(col)) g.FillPath(br, path);
                        else
                        {
                            using (var p = new Pen(col, r.Height))
                            {
                                if (n.Style == "dashed") p.DashStyle = DashStyle.Dash; else if (n.Style == "dotted") p.DashStyle = DashStyle.Dot;
                                g.DrawLine(p, r.X, r.Y + r.Height / 2f, r.Right, r.Y + r.Height / 2f);
                            }
                        }
                        g.Restore(st);
                        return;
                    }
                case "bar":
                    {
                        var st = g.Save(); g.SmoothingMode = SmoothingMode.AntiAlias;
                        using (var path = Round(r, r.Height / 2)) using (var br = new SolidBrush(n.Bg)) g.FillPath(br, path);
                        int fw = (int)Math.Round(r.Width * Math.Max(0f, Math.Min(100f, n.Pct)) / 100f);
                        if (fw > 0)
                        {
                            g.SetClip(new Rectangle(r.X, r.Y, fw, r.Height));
                            using (var path = Round(new Rectangle(r.X, r.Y, Math.Max(fw, r.Height), r.Height), r.Height / 2)) using (var br = new SolidBrush(n.Fill)) g.FillPath(br, path);
                        }
                        g.Restore(st);
                        return;
                    }
            }
            // ---- box ----
            Color inner = under;
            {
                var st = g.Save();
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int rad = Math.Min(e.S(n.Radius), Math.Min(r.Width, r.Height) / 2);
                using (var path = Round(r, rad))
                {
                    if (n.Bg2.A > 0)
                    {
                        using (var br = new LinearGradientBrush(r, n.Bg, n.Bg2, 45f)) g.FillPath(br, path);
                        inner = Pal.Mix(n.Bg, n.Bg2, 0.4f);
                    }
                    else if (n.Bg.A > 0) { using (var br = new SolidBrush(n.Bg)) g.FillPath(br, path); inner = Pal.Over(under, n.Bg); }
                    if (n.BarW > 0)
                    {
                        g.SetClip(path, CombineMode.Intersect);
                        using (var br = new SolidBrush(n.Bar)) g.FillRectangle(br, r.X, r.Y, e.S(n.BarW), r.Height);
                    }
                }
                g.Restore(st);
                if (n.BorderW > 0 && n.Border.A > 0)
                {
                    int bw = Math.Max(1, e.S(n.BorderW));
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var p = new Pen(n.Border, bw))
                    {
                        if (n.Sides == "ltrb")
                            using (var path = Round(new Rectangle(r.X + bw / 2, r.Y + bw / 2, r.Width - bw, r.Height - bw), Math.Max(0, rad - bw / 2))) g.DrawPath(p, path);
                        else
                        {
                            p.Alignment = PenAlignment.Inset;
                            if (n.HasSide('l')) g.DrawLine(p, r.X + bw / 2f, r.Y, r.X + bw / 2f, r.Bottom);
                            if (n.HasSide('r')) g.DrawLine(p, r.Right - bw / 2f, r.Y, r.Right - bw / 2f, r.Bottom);
                            if (n.HasSide('t')) g.DrawLine(p, r.X, r.Y + bw / 2f, r.Right, r.Y + bw / 2f);
                            if (n.HasSide('b')) g.DrawLine(p, r.X, r.Bottom - bw / 2f, r.Right, r.Bottom - bw / 2f);
                        }
                    }
                    g.SmoothingMode = SmoothingMode.Default;
                }
            }
            foreach (var k in n.Kids) Paint(g, k, x, y, inner, e);
        }

        /// <summary>The deepest node with a link at the point (relative to the tree's top-left), or null.</summary>
        public static RNode LinkAt(RNode n, int px, int py)
        {
            int x = px - n.R.X, y = py - n.R.Y;
            if (x < 0 || y < 0 || x >= n.R.Width || y >= n.R.Height) return null;
            for (int i = n.Kids.Count - 1; i >= 0; i--) { var h = LinkAt(n.Kids[i], x, y); if (h != null) return h; }
            return n.Href != null && BlockHtml.SafeHref(n.Href) != null ? n : null;
        }
    }
}
