using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Konbini.BgRemove;

namespace Konbini.Thumbs
{
    /// <summary>One generated idea: a look (style) plus a text hook, rendered from the user's picture.</summary>
    public class ThumbIdea : ThumbVariant
    {
        public ThumbStyle Style;
        public string Hook;
        public int Seed;
        public bool Kept; // the user wants it kept when a new batch is made
    }

    /// <summary>Endless thumbnail ideas: every batch mixes genre looks and reference looks with text hooks, so the
    /// user can generate, keep the promising ones and branch from them ("More like this"). CPU only, no generative AI:
    /// each idea re-composes the user's own picture.</summary>
    public static class IdeaEngine
    {
        const int W = ThumbAnalyzer.W, H = ThumbAnalyzer.H;

        /// <summary>A batch of new ideas. <paramref name="pool"/> is the looks to draw from (genres and/or references).</summary>
        public static List<ThumbIdea> Batch(ThumbReport r, IList<ThumbStyle> pool, IList<string> hooks, string userText, int count, int seed, Func<bool> cancelled)
        {
            var rnd = new Random(seed);
            var looks = pool.OrderBy(x => rnd.Next()).ToList();
            var plan = new List<ThumbIdea>();
            for (int i = 0; i < count; i++)
            {
                var style = looks[i % looks.Count].Jitter(rnd, looks[i % looks.Count].FromReference ? 0.25f : 0.6f);
                string hook = PickHook(rnd, style, hooks, userText, i);
                plan.Add(new ThumbIdea { Style = style, Hook = hook, Seed = rnd.Next() });
            }
            RenderAll(r, plan, cancelled);
            return plan;
        }

        /// <summary>Variations on one idea: same look, different details and hooks.</summary>
        public static List<ThumbIdea> MoreLike(ThumbReport r, ThumbIdea idea, IList<string> hooks, string userText, int count, int seed, Func<bool> cancelled)
        {
            var rnd = new Random(seed);
            var plan = new List<ThumbIdea>();
            for (int i = 0; i < count; i++)
            {
                var style = idea.Style.Jitter(rnd, 0.45f);
                string hook = i % 2 == 0 && !string.IsNullOrEmpty(idea.Hook) ? idea.Hook : PickHook(rnd, style, hooks, userText, i + 1);
                plan.Add(new ThumbIdea { Style = style, Hook = hook, Seed = rnd.Next() });
            }
            RenderAll(r, plan, cancelled);
            return plan;
        }

        static string PickHook(Random rnd, ThumbStyle s, IList<string> hooks, string userText, int i)
        {
            if (s.Text == TextLook.None) return "";
            userText = (userText ?? "").Trim();
            if (userText.Length > 0 && (i % 2 == 0 || hooks.Count == 0)) return userText;
            if (hooks.Count == 0) return "";
            var fit = hooks.Where(h => h.Split(' ').Length <= s.MaxWords).ToList();
            if (fit.Count == 0) fit = hooks.ToList();
            return fit[rnd.Next(fit.Count)];
        }

        static void RenderAll(ThumbReport r, List<ThumbIdea> plan, Func<bool> cancelled)
        {
            try
            {
                Parallel.For(0, plan.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)) }, i =>
                {
                    if (cancelled != null && cancelled()) return;
                    var idea = plan[i];
                    idea.Image = Render(r, idea.Style, idea.Hook, idea.Seed);
                    idea.Name = (idea.Style.FromReference ? "Like " + idea.Style.Name : idea.Style.Genre) + (idea.Hook.Length > 0 ? " · \"" + idea.Hook + "\"" : " · no text");
                    idea.Why = idea.Style.Note;
                });
            }
            catch (AggregateException ex) { foreach (var p in plan) p.Dispose(); throw ex.InnerException; }
            if (cancelled != null && cancelled()) { foreach (var p in plan) p.Dispose(); throw new OperationCanceledException(); }
        }

        /// <summary>Draws the user's picture in a style, with the hook text. 1280×720.</summary>
        public static unsafe Bitmap Render(ThumbReport r, ThumbStyle s, string hook, int seed)
        {
            bool subject = r.Alpha != null && !r.Subject.IsEmpty;
            bool cutout = s.Cutout && subject && r.SubjectArea < 0.45f; // a subject filling the frame has nothing to cut it out from
            Bitmap graded = Grade(r.Canvas, s);
            Bitmap o;
            RectangleF focus; // where the face (or subject) ends up, for the circle and arrow
            try
            {
                if (!cutout)
                {
                    RectangleF crop = new RectangleF(0, 0, W, H);
                    if (s.Zoom && (subject || r.Faces.Count > 0)) crop = ZoomCrop(r);
                    o = new Bitmap(W, H, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(o))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        g.DrawImage(graded, new Rectangle(0, 0, W, H), crop, GraphicsUnit.Pixel);
                    }
                    if (s.Bg == BgMode.Duotone) Duotone(o, s.BgA, s.BgB);
                    if (s.Bg == BgMode.DarkBlur || s.Darken > 0) DarkenAround(o, Math.Max(s.Darken, s.Bg == BgMode.DarkBlur ? 0.25f : 0), subject ? r.Alpha : null, crop);
                    var f = r.Faces.Count > 0 ? (RectangleF)r.Faces[0] : subject ? (RectangleF)r.Subject : new RectangleF(W * 0.4f, H * 0.3f, W * 0.2f, H * 0.4f);
                    float k = W / crop.Width;
                    focus = new RectangleF((f.X - crop.X) * k, (f.Y - crop.Y) * k, f.Width * k, f.Height * k);
                }
                else
                {
                    o = Background(r, graded, s);
                    focus = PlaceSubject(o, r, graded, s);
                }
            }
            finally { graded.Dispose(); }

            if (s.Vignette > 0.01f) Vignette(o, s.Vignette);
            if (s.Letterbox)
                using (var g = Graphics.FromImage(o)) { g.FillRectangle(Brushes.Black, 0, 0, W, H * 0.09f); g.FillRectangle(Brushes.Black, 0, H * 0.91f, W, H * 0.09f); }

            RectangleF textBox = RectangleF.Empty;
            if (!string.IsNullOrEmpty(hook) && s.Text != TextLook.None)
            {
                textBox = TextArea(s, cutout ? s.SubjectCX : (focus.X + focus.Width / 2) / W);
                DrawHook(o, hook, textBox, s);
            }
            if (s.Circle) Ring(o, focus, s.Accent);
            if (s.Arrow) ArrowTo(o, textBox, focus, s.Accent);
            if (s.Frame) using (var g = Graphics.FromImage(o)) using (var p = new Pen(s.Accent, 14)) g.DrawRectangle(p, 7, 7, W - 14, H - 14);
            return o;
        }

        // ---------- picture ----------

        static unsafe Bitmap Grade(Bitmap src, ThumbStyle s)
        {
            Bitmap o; lock (src) o = ThumbMaker.Clone(src); // GDI+ bitmaps can't be read by two threads at once
            float[] mean = null, std = null;
            float[] gain = null;
            if (s.RefMean != null)
            {
                StyleReader.ChannelStats(o, out mean, out std);
                // How much to stretch each channel's spread to match the example. Capped: a flat picture graded
                // towards a punchy one would otherwise blow its highlights out to white.
                gain = new float[3];
                for (int k = 0; k < 3; k++) gain[k] = Math.Max(0.6f, Math.Min(1.6f, s.RefStd[k] / Math.Max(1f, std[k])));
            }
            var bd = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < W; x++)
                    {
                        float b = row[x * 3], g = row[x * 3 + 1], r = row[x * 3 + 2];
                        if (mean != null)
                        {
                            // Match the reference's colour balance (75%), like a colour-transfer grade.
                            b = b * 0.25f + 0.75f * ((b - mean[0]) * gain[0] + s.RefMean[0]);
                            g = g * 0.25f + 0.75f * ((g - mean[1]) * gain[1] + s.RefMean[1]);
                            r = r * 0.25f + 0.75f * ((r - mean[2]) * gain[2] + s.RefMean[2]);
                        }
                        float l = 0.299f * r + 0.587f * g + 0.114f * b;
                        r = l + (r - l) * s.Sat; g = l + (g - l) * s.Sat; b = l + (b - l) * s.Sat;
                        r = (r - 128) * s.Contrast + 128 + s.Warm * 22; g = (g - 128) * s.Contrast + 128 + s.Warm * 6; b = (b - 128) * s.Contrast + 128 - s.Warm * 22;
                        row[x * 3] = ThumbMaker.Clamp(b); row[x * 3 + 1] = ThumbMaker.Clamp(g); row[x * 3 + 2] = ThumbMaker.Clamp(r);
                    }
                }
            }
            finally { o.UnlockBits(bd); }
            return o;
        }

        static Bitmap Background(ThumbReport r, Bitmap graded, ThumbStyle s)
        {
            Bitmap o;
            switch (s.Bg)
            {
                case BgMode.Gradient:
                    o = new Bitmap(W, H, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(o))
                    using (var br = new LinearGradientBrush(new Rectangle(0, 0, W, H), s.BgA, s.BgB, s.GradientAngle)) g.FillRectangle(br, 0, 0, W, H);
                    return o;
                case BgMode.Split:
                    o = new Bitmap(W, H, PixelFormat.Format24bppRgb);
                    using (var g = Graphics.FromImage(o))
                    {
                        using (var a = new SolidBrush(s.BgA)) g.FillRectangle(a, 0, 0, W, H);
                        using (var b = new SolidBrush(s.BgB)) g.FillPolygon(b, new[] { new PointF(W * 0.56f, 0), new PointF(W, 0), new PointF(W, H), new PointF(W * 0.44f, H) });
                    }
                    return o;
            }
            // The picture's own background, with the subject filled in from its surroundings so the moved or
            // resized cut-out doesn't leave a ghost of itself behind.
            using (var plate = CleanPlate(graded, r.Alpha))
                switch (s.Bg)
                {
                    case BgMode.Duotone:
                        o = ThumbMaker.Blur(plate, 4); Duotone(o, s.BgA, s.BgB); return o;
                    case BgMode.Blur:
                        return ThumbMaker.Blur(plate, 10);
                    case BgMode.DarkBlur:
                        o = ThumbMaker.Blur(plate, 10); Darken(o, Math.Max(0.3f, s.Darken)); return o;
                    default:
                        o = ThumbMaker.Clone(plate); if (s.Darken > 0) Darken(o, s.Darken); return o;
                }
        }

        // Fills the subject with colour diffused in from the pixels around it, on a coarse grid, blended back in
        // through a slightly grown mask. Rough, but behind a bigger cut-out only its colours show.
        static unsafe Bitmap CleanPlate(Bitmap src, float[] alpha)
        {
            const int S = 8, GW = W / S, GH = H / S;
            var sum = new float[GW * GH * 3]; var wt = new float[GW * GH];
            var o = ThumbMaker.Clone(src);
            var bd = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < W; x++)
                    {
                        float w = alpha[y * W + x] < 0.05f ? 1 : 0;
                        if (w == 0) continue;
                        int c = (y / S) * GW + x / S;
                        sum[c * 3] += row[x * 3]; sum[c * 3 + 1] += row[x * 3 + 1]; sum[c * 3 + 2] += row[x * 3 + 2]; wt[c] += 1;
                    }
                }
                var col = new float[GW * GH * 3]; var known = new bool[GW * GH];
                for (int c = 0; c < GW * GH; c++)
                    if (wt[c] > S * S * 0.3f) { known[c] = true; for (int k = 0; k < 3; k++) col[c * 3 + k] = sum[c * 3 + k] / wt[c]; }
                // Diffuse into the unknown cells until every cell has a colour.
                for (int pass = 0; pass < GW + GH; pass++)
                {
                    bool any = false; var next = (float[])col.Clone(); var nk = (bool[])known.Clone();
                    for (int gy = 0; gy < GH; gy++)
                        for (int gx = 0; gx < GW; gx++)
                        {
                            int c = gy * GW + gx; if (known[c]) continue;
                            float r0 = 0, g0 = 0, b0 = 0; int n = 0;
                            for (int dy = -1; dy <= 1; dy++)
                                for (int dx = -1; dx <= 1; dx++)
                                {
                                    int nx = gx + dx, ny = gy + dy; if (nx < 0 || ny < 0 || nx >= GW || ny >= GH) continue;
                                    int q = ny * GW + nx; if (!known[q]) continue;
                                    b0 += col[q * 3]; g0 += col[q * 3 + 1]; r0 += col[q * 3 + 2]; n++;
                                }
                            if (n == 0) { any = true; continue; }
                            next[c * 3] = b0 / n; next[c * 3 + 1] = g0 / n; next[c * 3 + 2] = r0 / n; nk[c] = true;
                        }
                    col = next; known = nk;
                    if (!any) break;
                }
                var grown = BackgroundRemover.Box(alpha, W, H, 12);
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    float fy = Math.Max(0, Math.Min(GH - 1.001f, y / (float)S - 0.5f)); int y0 = (int)fy; float ty = fy - y0;
                    for (int x = 0; x < W; x++)
                    {
                        float m = Math.Min(1, Math.Max(alpha[y * W + x], grown[y * W + x]) * 2.5f);
                        if (m <= 0.01f) continue;
                        float fx = Math.Max(0, Math.Min(GW - 1.001f, x / (float)S - 0.5f)); int x0 = (int)fx; float tx = fx - x0;
                        int a = y0 * GW + x0, b = a + 1, c = a + GW, d = c + 1;
                        for (int k = 0; k < 3; k++)
                        {
                            float v = (col[a * 3 + k] * (1 - tx) + col[b * 3 + k] * tx) * (1 - ty) + (col[c * 3 + k] * (1 - tx) + col[d * 3 + k] * tx) * ty;
                            row[x * 3 + k] = ThumbMaker.Clamp(row[x * 3 + k] * (1 - m) + v * m);
                        }
                    }
                }
            }
            finally { o.UnlockBits(bd); }
            return o;
        }

        // Cuts the subject out of the graded picture (with outline and glow) and places it per the style.
        // Returns where the face or subject ended up.
        static unsafe RectangleF PlaceSubject(Bitmap o, ThumbReport r, Bitmap graded, ThumbStyle s)
        {
            int pad = (int)Math.Max(s.OutlineW, s.Glow.IsEmpty ? 0 : 26) + 4;
            Rectangle box = Rectangle.Union(r.Subject, AlphaBounds(r.Alpha)); box.Inflate(pad, pad); box.Intersect(new Rectangle(0, 0, W, H)); // soft edges reach past the subject box: cropping them leaves seams
            float[] grown = s.OutlineW > 0 ? BackgroundRemover.Box(r.Alpha, W, H, Math.Max(1, (int)s.OutlineW)) : null;
            float[] glow = !s.Glow.IsEmpty ? BackgroundRemover.Box(r.Alpha, W, H, 22) : null;
            using (var piece = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb))
            {
                var gi = graded.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                var pi = piece.LockBits(new Rectangle(0, 0, box.Width, box.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < box.Height; y++)
                    {
                        byte* rg = (byte*)gi.Scan0 + (y + box.Y) * gi.Stride, rp = (byte*)pi.Scan0 + y * pi.Stride;
                        for (int x = 0; x < box.Width; x++)
                        {
                            int k = (y + box.Y) * W + x + box.X;
                            float a = r.Alpha[k];
                            float edge = grown != null ? Math.Min(1, Math.Max(0, (grown[k] - 0.08f) * 6f)) : 0;
                            float gl = glow != null ? Math.Min(1, glow[k] * 2.2f) * 0.85f : 0;
                            // subject over outline over glow
                            float cb = s.Glow.B, cg = s.Glow.G, cr = s.Glow.R, ca = gl;
                            if (edge > 0) { cb = cb * (1 - edge) + s.OutlineColour.B * edge; cg = cg * (1 - edge) + s.OutlineColour.G * edge; cr = cr * (1 - edge) + s.OutlineColour.R * edge; ca = Math.Max(ca, edge); }
                            int px = (x + box.X) * 3;
                            cb = cb * (1 - a) + rg[px] * a; cg = cg * (1 - a) + rg[px + 1] * a; cr = cr * (1 - a) + rg[px + 2] * a; ca = Math.Max(ca, a);
                            rp[x * 4] = ThumbMaker.Clamp(cb); rp[x * 4 + 1] = ThumbMaker.Clamp(cg); rp[x * 4 + 2] = ThumbMaker.Clamp(cr); rp[x * 4 + 3] = ThumbMaker.Clamp(ca * 255);
                        }
                    }
                }
                finally { graded.UnlockBits(gi); piece.UnlockBits(pi); }

                float scale = s.SubjectH * H / r.Subject.Height;
                scale = Math.Min(scale, W * 0.8f / r.Subject.Width);
                scale = Math.Max(0.2f, Math.Min(2.6f, scale));
                float subjW = r.Subject.Width * scale, subjH = r.Subject.Height * scale;
                float sx = s.SubjectCX * W - subjW / 2, sy = s.SubjectBottom * H - subjH;
                var dest = new RectangleF(sx - (r.Subject.X - box.X) * scale, sy - (r.Subject.Y - box.Y) * scale, box.Width * scale, box.Height * scale);
                using (var g = Graphics.FromImage(o))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(piece, dest);
                }
                var f = r.Faces.Count > 0 ? (RectangleF)r.Faces[0] : new RectangleF(r.Subject.X, r.Subject.Y, r.Subject.Width, Math.Min(r.Subject.Height, r.Subject.Width));
                return new RectangleF(sx + (f.X - r.Subject.X) * scale, sy + (f.Y - r.Subject.Y) * scale, f.Width * scale, f.Height * scale);
            }
        }

        static Rectangle AlphaBounds(float[] a)
        {
            int x0 = W, y0 = H, x1 = -1, y1 = -1;
            for (int y = 0; y < H; y++)
                for (int x = 0, k = y * W; x < W; x++, k++)
                    if (a[k] > 0.02f) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            return x1 < 0 ? Rectangle.Empty : Rectangle.FromLTRB(x0, y0, x1 + 1, y1 + 1);
        }

        static RectangleF ZoomCrop(ThumbReport r)
        {
            RectangleF focus = r.Faces.Count > 0 ? (RectangleF)r.Faces[0] : (RectangleF)r.Subject;
            float wantH = r.Faces.Count > 0 ? focus.Height / 0.4f : focus.Height / 0.85f;
            float ch = Math.Max(H * 0.45f, Math.Min(H, wantH)), cw = ch * 16 / 9;
            float cx = focus.X + focus.Width / 2, cy = focus.Y + focus.Height / 2 + (r.Faces.Count > 0 ? ch * 0.12f : 0);
            cx += (cx < W / 2f ? 1 : -1) * cw / 6;
            return new RectangleF(Math.Max(0, Math.Min(W - cw, cx - cw / 2)), Math.Max(0, Math.Min(H - ch, cy - ch / 2)), cw, ch);
        }

        static unsafe void Duotone(Bitmap o, Color dark, Color light)
        {
            var bd = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < W; x++)
                    {
                        float l = (row[x * 3] * 29 + row[x * 3 + 1] * 150 + row[x * 3 + 2] * 77) / 65280f;
                        row[x * 3] = ThumbMaker.Clamp(dark.B + (light.B - dark.B) * l);
                        row[x * 3 + 1] = ThumbMaker.Clamp(dark.G + (light.G - dark.G) * l);
                        row[x * 3 + 2] = ThumbMaker.Clamp(dark.R + (light.R - dark.R) * l);
                    }
                }
            }
            finally { o.UnlockBits(bd); }
        }

        static void Darken(Bitmap o, float amount)
        {
            using (var g = Graphics.FromImage(o)) using (var b = new SolidBrush(Color.FromArgb((int)(Math.Min(0.85f, amount) * 255), 0, 0, 0))) g.FillRectangle(b, 0, 0, W, H);
        }

        // Darkens the picture but not the subject (its mask is in canvas coordinates; crop maps output to canvas).
        static unsafe void DarkenAround(Bitmap o, float amount, float[] alpha, RectangleF crop)
        {
            if (alpha == null) { Darken(o, amount); return; }
            amount = Math.Min(0.85f, amount);
            var bd = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    int sy = Math.Min(H - 1, (int)(crop.Y + y * crop.Height / H));
                    for (int x = 0; x < W; x++)
                    {
                        int sx = Math.Min(W - 1, (int)(crop.X + x * crop.Width / W));
                        float m = 1 - amount * (1 - alpha[sy * W + sx]);
                        row[x * 3] = (byte)(row[x * 3] * m); row[x * 3 + 1] = (byte)(row[x * 3 + 1] * m); row[x * 3 + 2] = (byte)(row[x * 3 + 2] * m);
                    }
                }
            }
            finally { o.UnlockBits(bd); }
        }

        static unsafe void Vignette(Bitmap o, float amount)
        {
            var bd = o.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    float dy = (y - H / 2f) / (H / 2f);
                    for (int x = 0; x < W; x++)
                    {
                        float dx = (x - W / 2f) / (W / 2f), d = (dx * dx + dy * dy) / 2;
                        float m = 1 - Math.Min(0.9f, amount * d * 1.3f);
                        row[x * 3] = (byte)(row[x * 3] * m); row[x * 3 + 1] = (byte)(row[x * 3 + 1] * m); row[x * 3 + 2] = (byte)(row[x * 3 + 2] * m);
                    }
                }
            }
            finally { o.UnlockBits(bd); }
        }

        // ---------- text and marks ----------

        // The style's text box, or the side opposite the subject. Kept clear of the length badge.
        static RectangleF TextArea(ThumbStyle s, float subjectCX)
        {
            RectangleF b = !s.TextBox.IsEmpty ? new RectangleF(s.TextBox.X * W, s.TextBox.Y * H, s.TextBox.Width * W, s.TextBox.Height * H)
                : subjectCX >= 0.5f ? new RectangleF(W * 0.04f, H * 0.1f, W * (subjectCX - 0.2f), H * 0.62f)
                : new RectangleF(W * (subjectCX + 0.2f), H * 0.1f, W * (0.96f - subjectCX - 0.2f), H * 0.62f);
            if (b.Width < W * 0.3f) b = new RectangleF(W * 0.04f, H * 0.05f, W * 0.92f, H * 0.3f);
            if (b.Height < H * 0.12f) { b.Y -= (H * 0.12f - b.Height) / 2; b.Height = H * 0.12f; }
            if (b.Bottom > H * 0.8f && b.Right > W * 0.8f) b.Width = Math.Max(W * 0.3f, W * 0.78f - b.X);
            b.Intersect(new RectangleF(W * 0.02f, H * 0.03f, W * 0.96f, H * 0.94f));
            if (s.TextScale < 1) { float nh = b.Height * s.TextScale; b.Y += (b.Height - nh) / 2; b.Height = nh; }
            return b;
        }

        static void DrawHook(Bitmap img, string text, RectangleF box, ThumbStyle s)
        {
            text = text.ToUpperInvariant();
            using (var family = ThumbMaker.TextFont())
            using (var g = Graphics.FromImage(img))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Near })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // Words are never broken: try every split into 1–3 lines and keep the one that can be drawn biggest.
                var words = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                string[] best = new[] { text }; float size = 16;
                foreach (var lines in Splits(words))
                    using (var p = LinesPath(lines, family, 100, fmt))
                    {
                        var bb = p.GetBounds();
                        float fit = Math.Min(box.Height * 0.9f, 100 * Math.Min(box.Width / bb.Width, box.Height / bb.Height));
                        if (fit > size) { size = fit; best = lines; }
                    }
                GraphicsPath path = LinesPath(best, family, size, fmt);
                var b0 = path.GetBounds();
                using (var m = new Matrix())
                {
                    m.Translate(box.X + (box.Width - b0.Width) / 2 - b0.X, box.Y + (box.Height - b0.Height) / 2 - b0.Y);
                    path.Transform(m);
                }
                if (Math.Abs(s.TextTilt) > 0.2f)
                    using (var m = new Matrix()) { var c = path.GetBounds(); m.RotateAt(s.TextTilt, new PointF(c.X + c.Width / 2, c.Y + c.Height / 2)); path.Transform(m); }
                var bounds = path.GetBounds();
                float stroke = Math.Max(4, size * 0.13f);
                // Outline and plain text must stand out from whatever ended up behind them.
                Color fill = s.TextFill, edge = s.TextStroke;
                if (s.Text == TextLook.Outline || s.Text == TextLook.Plain)
                {
                    double under = MeanLum(img, bounds);
                    if (Math.Abs(Lum(fill) - under) < 0.35) { fill = under > 0.5 ? Color.FromArgb(18, 18, 22) : Color.White; edge = under > 0.5 ? Color.White : Color.Black; }
                }
                switch (s.Text)
                {
                    case TextLook.Sticker:
                        var pad = RectangleF.Inflate(bounds, size * 0.22f, size * 0.16f);
                        using (var p = Theme.RoundRect(pad, size * 0.18f))
                        {
                            using (var sh = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) { g.TranslateTransform(6, 8); g.FillPath(sh, p); g.ResetTransform(); }
                            using (var br = new SolidBrush(s.BoxColour)) g.FillPath(br, p);
                        }
                        using (var br = new SolidBrush(Contrasting(s.BoxColour, s.TextFill))) g.FillPath(br, path);
                        break;
                    case TextLook.Band:
                        var band = new RectangleF(0, bounds.Y - size * 0.25f, bounds.Bottom > H * 0.75f ? W * 0.8f : W, bounds.Height + size * 0.5f);
                        using (var br = new SolidBrush(Color.FromArgb(200, 10, 10, 14))) g.FillRectangle(br, band);
                        using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                        break;
                    case TextLook.Plain:
                        using (var sp = (GraphicsPath)path.Clone())
                        using (var m = new Matrix())
                        using (var br = new SolidBrush(Color.FromArgb(Lum(fill) > 0.5 ? 150 : 60, 0, 0, 0)))
                        { m.Translate(size * 0.04f, size * 0.06f); sp.Transform(m); g.FillPath(br, sp); }
                        using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                        break;
                    default:
                        using (var sp = (GraphicsPath)path.Clone())
                        using (var m = new Matrix())
                        using (var pen = new Pen(Color.FromArgb(140, 0, 0, 0), stroke * 1.6f) { LineJoin = LineJoin.Round })
                        { m.Translate(stroke * 0.35f, stroke * 0.5f); sp.Transform(m); g.DrawPath(pen, sp); }
                        using (var pen = new Pen(edge, stroke) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
                        using (var br = new SolidBrush(fill)) g.FillPath(br, path);
                        break;
                }
                path.Dispose();
            }
        }

        static IEnumerable<string[]> Splits(string[] w)
        {
            yield return new[] { string.Join(" ", w) };
            for (int a = 1; a < w.Length; a++)
            {
                yield return new[] { string.Join(" ", w, 0, a), string.Join(" ", w, a, w.Length - a) };
                for (int b = a + 1; b < w.Length; b++)
                    yield return new[] { string.Join(" ", w, 0, a), string.Join(" ", w, a, b - a), string.Join(" ", w, b, w.Length - b) };
            }
        }

        static GraphicsPath LinesPath(string[] lines, FontFamily family, float size, StringFormat fmt)
        {
            var p = new GraphicsPath();
            for (int i = 0; i < lines.Length; i++) p.AddString(lines[i], family, (int)FontStyle.Regular, size, new PointF(0, i * size * 1.02f), fmt);
            return p;
        }

        static double MeanLum(Bitmap img, RectangleF r)
        {
            r.Intersect(new RectangleF(0, 0, img.Width - 1, img.Height - 1));
            if (r.Width < 2 || r.Height < 2) return 0.5;
            double sum = 0; int n = 0;
            for (int j = 0; j < 8; j++)
                for (int i = 0; i < 12; i++) { sum += Lum(img.GetPixel((int)(r.X + r.Width * (i + 0.5f) / 12), (int)(r.Y + r.Height * (j + 0.5f) / 8))); n++; }
            return sum / n;
        }

        static double Lum(Color c) { return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255; }
        static Color Contrasting(Color bg, Color want) { return Math.Abs(Lum(bg) - Lum(want)) > 0.4 ? want : Lum(bg) > 0.5 ? Color.Black : Color.White; }

        static void Ring(Bitmap img, RectangleF focus, Color c)
        {
            if (focus.Width < 10 || focus.Width > W * 0.45f) return;
            var r = RectangleF.Inflate(focus, focus.Width * 0.25f, focus.Height * 0.25f);
            using (var g = Graphics.FromImage(img))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = new Pen(Color.FromArgb(120, 0, 0, 0), 16)) g.DrawEllipse(p, r.X + 3, r.Y + 4, r.Width, r.Height);
                using (var p = new Pen(c, 11)) g.DrawEllipse(p, r);
            }
        }

        static void ArrowTo(Bitmap img, RectangleF from, RectangleF to, Color c)
        {
            if (to.Width < 10 || to.Width > W * 0.45f) return;
            var target = new PointF(to.X + to.Width / 2, to.Y + to.Height / 2);
            PointF start = from.IsEmpty ? new PointF(target.X < W / 2 ? W * 0.85f : W * 0.15f, H * 0.2f)
                : new PointF(target.X > from.X + from.Width / 2 ? from.Right - from.Width * 0.15f : from.X + from.Width * 0.15f, from.Bottom + 10);
            float dx = target.X - start.X, dy = target.Y - start.Y, len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 120) return;
            var end = new PointF(target.X - dx / len * (to.Width * 0.75f), target.Y - dy / len * (to.Height * 0.75f));
            using (var g = Graphics.FromImage(img))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var cap = new AdjustableArrowCap(3, 3))
                {
                    using (var p = new Pen(Color.Black, 26) { CustomEndCap = cap, StartCap = LineCap.Round }) g.DrawLine(p, start, end);
                    using (var p = new Pen(c, 16) { CustomEndCap = cap, StartCap = LineCap.Round }) g.DrawLine(p, start, end);
                }
            }
        }
    }

    /// <summary>Short thumbnail text ideas from the video title. Template-based, offline: starting points to try.</summary>
    public static class Hooks
    {
        static readonly HashSet<string> Stop = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "a","an","the","and","or","but","to","of","in","on","for","with","my","your","i","we","you","is","it","this","that","how","what","why","when","at","by","from","so","be","are","was","do","did","just","about","into","after","before","vs","its","it's","i'm","me","our","their","one","tried","tested","built","made","bought","spent","got","went","did","does","get","make","made","use","using","new","video","ever","every","day","days" };

        static readonly string[] Generic = { "I QUIT", "IT WORKED", "DON'T DO THIS", "WORTH IT?", "FINALLY", "NEVER AGAIN", "THE TRUTH", "NO WAY", "TOO EASY", "BIG MISTAKE", "BEFORE / AFTER", "WAIT…", "IT'S OVER", "WOW" };

        public static List<string> From(string title, string userText)
        {
            var list = new List<string>();
            Action<string> add = h => { h = Regex.Replace(h.Trim(), @"\s+", " ").ToUpperInvariant(); if (h.Length > 0 && h.Length <= 24 && !list.Contains(h)) list.Add(h); };
            if (!string.IsNullOrWhiteSpace(userText)) add(userText);
            title = title ?? "";
            // Numbers and money from the title.
            foreach (Match m in Regex.Matches(title, @"\$\s?\d[\d,.]*\s?[kKmM]?|\d[\d,.]*\s?(?:%|k|K|M)?"))
            {
                string n = m.Value.Replace(" ", "");
                var after = Regex.Match(title.Substring(m.Index + m.Length), @"^\s*([A-Za-z]+)");
                string unit = after.Success ? after.Groups[1].Value : "";
                if (n.StartsWith("$")) { add(n + "?!"); add(n + " VS " + (n.Length > 2 ? "$" + Bigger(n.Substring(1)) : "$1000")); }
                else if (unit.Length > 0 && Regex.IsMatch(unit, "^(day|days|hour|hours|week|weeks|month|months|year|years)$", RegexOptions.IgnoreCase)) { add(n + " " + unit); add("DAY " + n); }
                else if (n.EndsWith("%")) add(n + "?!");
                else add(n + (unit.Length > 0 ? " " + unit : ""));
            }
            // Key words: the longest content words.
            var words = Regex.Matches(title, @"[A-Za-z][A-Za-z'’-]+").Cast<Match>().Select(m => m.Value).Where(w => !Stop.Contains(w) && w.Length > 2).ToList();
            var keys = words.OrderByDescending(w => w.Length).Take(3).ToList();
            if (keys.Count > 0)
            {
                string k = keys[0];
                add(k + "?!"); add("THE " + k); add("NO MORE " + k); add(k + " HACK"); add("STOP " + (words.Count > 0 ? words[0] : k));
                if (keys.Count > 1) { add(keys[1] + " " + keys[0]); add(keys[0] + " VS " + keys[1]); }
            }
            if (Regex.IsMatch(title, @"\b(i|we)\s+(tried|tested|built|made|bought|quit|lived|spent)\b", RegexOptions.IgnoreCase)) { add("I TRIED IT"); add("IT WORKED?"); }
            if (Regex.IsMatch(title, @"\bhow\b", RegexOptions.IgnoreCase)) { add("HOW?!"); add("EASY WAY"); }
            if (Regex.IsMatch(title, @"\b(best|worst|ranking|ranked|top)\b", RegexOptions.IgnoreCase)) { add("RANKED"); add("#1?"); }
            foreach (var g in Generic) add(g);
            return list;
        }

        static string Bigger(string n)
        {
            double v; return double.TryParse(n.Replace(",", ""), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out v) ? ((long)(v * 100)).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : "1000";
        }
    }
}
