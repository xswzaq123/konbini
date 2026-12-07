using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;

namespace Konbini.Thumbs
{
    public class ThumbVariant : IDisposable
    {
        public string Name, Why;
        public Bitmap Image; // 1280×720
        public void Dispose() { if (Image != null) { Image.Dispose(); Image = null; } }
    }

    /// <summary>Makes improved versions of a thumbnail from its report: colour and contrast boost, subject cut out
    /// with an outline over a darker background, a tighter crop, and layouts with big outlined text. Plain GDI+
    /// pixel work, so it runs on any PC in a few seconds.</summary>
    public static class ThumbMaker
    {
        const int W = ThumbAnalyzer.W, H = ThumbAnalyzer.H;
        static readonly Color Yellow = Color.FromArgb(255, 222, 0), White = Color.White;

        public static List<ThumbVariant> Make(ThumbReport r, string text, Func<bool> cancelled)
        {
            text = (text ?? "").Trim();
            var list = new List<ThumbVariant>();
            bool subject = r.Alpha != null && !r.Subject.IsEmpty;
            Color accent = PickAccent(r.Canvas);
            Action check = () => { if (cancelled != null && cancelled()) throw new OperationCanceledException(); };
            try
            {
                using (var punched = Punch(r.Canvas))
                {
                    check();
                    var v = Clone(punched);
                    if (text.Length > 0) DrawText(v, text, FreeArea(r, false), accent, true);
                    list.Add(new ThumbVariant { Name = "Punch up", Why = "Stronger colour, contrast and sharpness so it stands out in a busy feed." + (text.Length > 0 ? " Text in the clearest area." : ""), Image = v });
                    check();

                    if (subject)
                    {
                        var pop = Pop(punched, r.Alpha, 0.55f, 10);
                        list.Add(new ThumbVariant { Name = "Subject pop", Why = "The subject is outlined and the background darkened and softened, so the eye goes straight to it.", Image = pop });
                        check();

                        float subjH = (float)(r.Faces.Count > 0 ? Math.Max(r.Faces[0].Height * 2.6f, r.Subject.Height * 0.6f) : r.Subject.Height);
                        if (subjH < H * 0.7f)
                        {
                            var zoom = Zoom(punched, r);
                            if (text.Length > 0) DrawText(zoom, text, new RectangleF(W * 0.04f, H * 0.05f, W * 0.92f, H * 0.30f), accent, true);
                            list.Add(new ThumbVariant { Name = "Zoom in", Why = "Cropped in so the " + (r.Faces.Count > 0 ? "face" : "subject") + " is bigger: it reads at small sizes.", Image = zoom });
                            check();
                        }

                        list.Add(new ThumbVariant { Name = text.Length > 0 ? "Text left, subject right" : "Subject right", Why = "A big cut-out on a soft background, with room for bold text.", Image = Layout(punched, r, text, accent, true) });
                        check();
                        if (text.Length > 0)
                            list.Add(new ThumbVariant { Name = "Subject left, text right", Why = "The mirror layout: worth testing against the other one.", Image = Layout(punched, r, text, White, false) });
                    }
                    if (text.Length > 0)
                    {
                        var band = Clone(punched);
                        DrawBand(band, text, accent == Yellow ? White : Yellow, r);
                        list.Add(new ThumbVariant { Name = "Text band", Why = "A dark band behind the text guarantees contrast whatever the picture.", Image = band });
                    }
                }
            }
            catch { foreach (var v in list) v.Dispose(); throw; }
            return list;
        }

        internal static Bitmap Clone(Bitmap b) { return b.Clone(new Rectangle(0, 0, b.Width, b.Height), PixelFormat.Format24bppRgb); }

        // Yellow is the classic thumbnail text colour; if the picture is already yellow, white stands out more.
        static unsafe Color PickAccent(Bitmap b)
        {
            int yellowish = 0, n = 0;
            var bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y += 8) { byte* row = (byte*)bd.Scan0 + y * bd.Stride; for (int x = 0; x < W; x += 8) { int bl = row[x * 3], g = row[x * 3 + 1], r = row[x * 3 + 2]; n++; if (r > 170 && g > 150 && bl < 110) yellowish++; } }
            }
            finally { b.UnlockBits(bd); }
            return yellowish > n / 8 ? White : Yellow;
        }

        /// <summary>Levels stretched to the 1st–99th percentile, saturation +25%, then a light unsharp mask.</summary>
        public static unsafe Bitmap Punch(Bitmap src)
        {
            var o = Clone(src);
            var hist = new int[256];
            var bd = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++) { byte* row = (byte*)bd.Scan0 + y * bd.Stride; for (int x = 0; x < W; x++) hist[(row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) >> 8]++; }
                int lo = 0, hi = 255, acc = 0, total = W * H;
                for (int i = 0; i < 256; i++) { acc += hist[i]; if (acc > total / 100) { lo = i; break; } }
                acc = 0;
                for (int i = 255; i >= 0; i--) { acc += hist[i]; if (acc > total / 100) { hi = i; break; } }
                lo = Math.Min(lo, 40); hi = Math.Max(hi, 215); // don't over-stretch already flat or extreme images
                float scale = 255f / Math.Max(1, hi - lo);
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < W; x++)
                    {
                        float b = (row[x * 3] - lo) * scale, g = (row[x * 3 + 1] - lo) * scale, r = (row[x * 3 + 2] - lo) * scale;
                        float l = 0.299f * r + 0.587f * g + 0.114f * b;
                        r = l + (r - l) * 1.25f; g = l + (g - l) * 1.25f; b = l + (b - l) * 1.25f;
                        row[x * 3] = Clamp(b); row[x * 3 + 1] = Clamp(g); row[x * 3 + 2] = Clamp(r);
                    }
                }
            }
            finally { o.UnlockBits(bd); }
            using (var blur = Blur(o, 4)) Sharpen(o, blur, 0.5f);
            return o;
        }

        internal static byte Clamp(float v) { return v < 0 ? (byte)0 : v > 255 ? (byte)255 : (byte)v; }

        /// <summary>A cheap, smooth blur: shrink by factor, then scale back up with bicubic filtering.</summary>
        internal static Bitmap Blur(Bitmap src, int factor)
        {
            int sw = Math.Max(1, src.Width / factor), sh = Math.Max(1, src.Height / factor);
            using (var small = new Bitmap(sw, sh, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(src, 0, 0, sw, sh); }
                var o = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(o))
                using (var ia = new ImageAttributes())
                {
                    ia.SetWrapMode(WrapMode.TileFlipXY);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(small, new Rectangle(0, 0, src.Width, src.Height), 0, 0, sw, sh, GraphicsUnit.Pixel, ia);
                }
                return o;
            }
        }

        static unsafe void Sharpen(Bitmap img, Bitmap blur, float amount)
        {
            var a = img.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            var b = blur.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++)
                {
                    byte* ra = (byte*)a.Scan0 + y * a.Stride, rb = (byte*)b.Scan0 + y * b.Stride;
                    for (int i = 0; i < W * 3; i++) ra[i] = Clamp(ra[i] + (ra[i] - rb[i]) * amount);
                }
            }
            finally { img.UnlockBits(a); blur.UnlockBits(b); }
        }

        /// <summary>Background darkened and blurred; subject on top with a white outline and a soft shadow.</summary>
        static unsafe Bitmap Pop(Bitmap img, float[] alpha, float darken, int outline)
        {
            Bitmap bg = Blur(img, 6);
            // Outline and shadow masks: the subject mask grown by blurring and thresholding.
            float[] grown = Konbini.BgRemove.BackgroundRemover.Box(alpha, W, H, outline);
            float[] shadow = Konbini.BgRemove.BackgroundRemover.Box(alpha, W, H, outline * 2);
            var o = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            var bi = bg.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var si = img.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var oi = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int sx = outline / 2, sy = outline; // shadow offset: down and to the right
                for (int y = 0; y < H; y++)
                {
                    byte* rb = (byte*)bi.Scan0 + y * bi.Stride, rs = (byte*)si.Scan0 + y * si.Stride, ro = (byte*)oi.Scan0 + y * oi.Stride;
                    for (int x = 0; x < W; x++)
                    {
                        int k = y * W + x;
                        int shY = Math.Max(0, y - sy), shX = Math.Max(0, x - sx);
                        float sh = Math.Min(1, shadow[shY * W + shX] * 1.4f) * 0.55f;
                        float edge = Math.Min(1, Math.Max(0, (grown[k] - 0.08f) * 6f));
                        float a = alpha[k];
                        for (int c = 0; c < 3; c++)
                        {
                            float v = rb[x * 3 + c] * darken * (1 - sh);
                            v = v * (1 - edge) + 255 * edge;          // white outline
                            v = v * (1 - a) + rs[x * 3 + c] * a;      // subject
                            ro[x * 3 + c] = Clamp(v);
                        }
                    }
                }
            }
            finally { bg.UnlockBits(bi); img.UnlockBits(si); o.UnlockBits(oi); bg.Dispose(); }
            return o;
        }

        // Crop so the face (or subject) is big, keeping 16:9 and staying inside the picture.
        static Bitmap Zoom(Bitmap img, ThumbReport r)
        {
            RectangleF focus = r.Faces.Count > 0 ? (RectangleF)r.Faces[0] : (RectangleF)r.Subject;
            float wantH = r.Faces.Count > 0 ? focus.Height / 0.38f : focus.Height / 0.8f;
            float ch = Math.Max(H * 0.4f, Math.Min(H, wantH)), cw = ch * 16 / 9;
            float cx = focus.X + focus.Width / 2, cy = focus.Y + focus.Height / 2 + (r.Faces.Count > 0 ? ch * 0.12f : 0);
            // Put the focus on a third rather than dead centre.
            cx += (cx < W / 2f ? 1 : -1) * cw / 6;
            float x = Math.Max(0, Math.Min(W - cw, cx - cw / 2)), y = Math.Max(0, Math.Min(H - ch, cy - ch / 2));
            var o = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(o))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, W, H), new RectangleF(x, y, cw, ch), GraphicsUnit.Pixel);
            }
            return o;
        }

        // Cut-out subject, scaled to about 92% of the height, on one side of a blurred dark copy; text on the other side.
        static unsafe Bitmap Layout(Bitmap img, ThumbReport r, string text, Color textColour, bool subjectRight)
        {
            var o = Blur(img, 10);
            using (var g = Graphics.FromImage(o))
            using (var dark = new SolidBrush(Color.FromArgb(110, 0, 0, 0))) g.FillRectangle(dark, 0, 0, W, H);
            using (var cut = Pop(img, r.Alpha, 1f, 10)) // same picture, used only for its outlined subject pixels
            {
                Rectangle s = r.Subject; s.Inflate(12, 12); s.Intersect(new Rectangle(0, 0, W, H));
                float scale = Math.Min(H * 0.92f / s.Height, W * 0.55f / s.Width);
                int dw = (int)(s.Width * scale), dh = (int)(s.Height * scale);
                int dx = subjectRight ? (int)(W * 0.97f) - dw : (int)(W * 0.03f), dy = H - dh; // stands on the bottom edge
                // Copy only the subject (alpha grown by the outline) so the soft background shows around it.
                float[] grown = Konbini.BgRemove.BackgroundRemover.Box(r.Alpha, W, H, 10);
                using (var piece = new Bitmap(s.Width, s.Height, PixelFormat.Format32bppArgb))
                {
                    var ci = cut.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                    var pi = piece.LockBits(new Rectangle(0, 0, s.Width, s.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        for (int y = 0; y < s.Height; y++)
                        {
                            byte* rc = (byte*)ci.Scan0 + (y + s.Y) * ci.Stride, rp = (byte*)pi.Scan0 + y * pi.Stride;
                            for (int x = 0; x < s.Width; x++)
                            {
                                int k = (y + s.Y) * W + x + s.X;
                                float a = Math.Max(r.Alpha[k], Math.Min(1, Math.Max(0, (grown[k] - 0.08f) * 6f)));
                                rp[x * 4] = rc[(x + s.X) * 3]; rp[x * 4 + 1] = rc[(x + s.X) * 3 + 1]; rp[x * 4 + 2] = rc[(x + s.X) * 3 + 2]; rp[x * 4 + 3] = Clamp(a * 255);
                            }
                        }
                    }
                    finally { cut.UnlockBits(ci); piece.UnlockBits(pi); }
                    using (var g = Graphics.FromImage(o))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(piece, new Rectangle(dx, dy, dw, dh));
                    }
                }
                if (text.Length > 0)
                {
                    float tx = subjectRight ? W * 0.04f : dx + dw + W * 0.02f, tw = subjectRight ? dx - W * 0.06f : W * 0.96f - tx;
                    if (tw < W * 0.3f) { tx = W * 0.04f; tw = W * 0.92f; }
                    DrawText(o, text, new RectangleF(tx, H * 0.12f, tw, H * 0.62f), textColour, true);
                }
            }
            return o;
        }

        // The area least covered by the subject and faces, never the length-badge corner.
        static RectangleF FreeArea(ThumbReport r, bool any)
        {
            var options = new[]
            {
                new RectangleF(W * 0.04f, H * 0.05f, W * 0.92f, H * 0.30f),   // top
                new RectangleF(W * 0.04f, H * 0.62f, W * 0.72f, H * 0.30f),   // bottom (clear of the badge)
                new RectangleF(W * 0.04f, H * 0.10f, W * 0.46f, H * 0.62f),   // left
                new RectangleF(W * 0.50f, H * 0.10f, W * 0.46f, H * 0.55f),   // right (above the badge)
            };
            return options.OrderBy(o => Covered(r, o)).First();
        }

        static float Covered(ThumbReport r, RectangleF area)
        {
            float c = 0;
            foreach (var f in r.Faces) { var i = RectangleF.Intersect(area, f); c += i.Width * i.Height * 4; }
            if (r.Alpha != null)
                for (int y = (int)area.Top; y < (int)area.Bottom; y += 8)
                    for (int x = (int)area.Left; x < (int)area.Right; x += 8)
                        c += r.Alpha[y * W + x] * 64;
            return c / Math.Max(1, area.Width * area.Height);
        }

        internal static FontFamily TextFont()
        {
            foreach (var name in new[] { "Segoe UI Black", "Arial Black", "Impact", "Segoe UI" })
                try { return new FontFamily(name); } catch (ArgumentException) { }
            return FontFamily.GenericSansSerif;
        }

        /// <summary>Big upper-case text, fitted to the box (up to 3 lines), with a thick dark outline and a shadow.</summary>
        public static void DrawText(Bitmap img, string text, RectangleF box, Color fill, bool shadow)
        {
            text = text.ToUpperInvariant();
            using (var family = TextFont())
            using (var g = Graphics.FromImage(img))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                // Biggest size whose wrapped text fits the box.
                float size = box.Height;
                GraphicsPath path = null;
                for (; size > 18; size *= 0.92f)
                {
                    if (path != null) path.Dispose();
                    path = new GraphicsPath();
                    path.AddString(text, family, (int)FontStyle.Regular, size, new RectangleF(box.X, box.Y, box.Width, box.Height * 3), fmt);
                    var bounds = path.GetBounds();
                    if (bounds.Width <= box.Width && bounds.Height <= box.Height && Lines(text, family, size, box.Width) <= 3) break;
                }
                // Re-centre vertically in the real box.
                var b = path.GetBounds();
                using (var m = new Matrix()) { m.Translate(0, box.Y + (box.Height - b.Height) / 2 - b.Y); path.Transform(m); }
                float stroke = Math.Max(4, size * 0.14f);
                if (shadow)
                    using (var sp = (GraphicsPath)path.Clone())
                    using (var m = new Matrix())
                    using (var pen = new Pen(Color.FromArgb(140, 0, 0, 0), stroke * 1.6f) { LineJoin = LineJoin.Round })
                    {
                        m.Translate(stroke * 0.35f, stroke * 0.5f); sp.Transform(m);
                        g.DrawPath(pen, sp);
                    }
                using (var pen = new Pen(Color.Black, stroke) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                path.Dispose();
            }
        }

        static int Lines(string text, FontFamily family, float size, float width)
        {
            using (var f = new Font(family, size, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var bmp = new Bitmap(1, 1))
            using (var g = Graphics.FromImage(bmp))
            {
                int chars, lines;
                g.MeasureString(text, f, new SizeF(width, 10000), StringFormat.GenericTypographic, out chars, out lines);
                return lines;
            }
        }

        // A dark translucent band across the top or bottom (whichever covers less of the subject), with the text on it.
        static void DrawBand(Bitmap img, string text, Color fill, ThumbReport r)
        {
            var top = new RectangleF(0, 0, W, H * 0.30f);
            var bottom = new RectangleF(0, H * 0.70f, W * 0.80f, H * 0.30f); // stops before the length badge
            var band = Covered(r, top) <= Covered(r, bottom) ? top : bottom;
            using (var g = Graphics.FromImage(img))
            using (var brush = new SolidBrush(Color.FromArgb(190, 10, 10, 14))) g.FillRectangle(brush, band);
            var inner = band; inner.Inflate(-W * 0.03f, -H * 0.03f);
            DrawText(img, text, inner, fill, false);
        }
    }
}
