using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using Konbini.BgRemove;
using Konbini.Conversion;

namespace Konbini.Thumbs
{
    public enum BgMode { Original, Blur, DarkBlur, Gradient, Duotone, Split }
    public enum TextLook { None, Outline, Plain, Sticker, Band }

    /// <summary>A thumbnail look, in numbers: where the subject goes and how big, what happens to the background,
    /// the colour grade, and how the text is placed and drawn. Positions are fractions of the frame. A style comes
    /// from a genre recipe (StyleLibrary) or is read from someone else's thumbnail (StyleReader).</summary>
    public class ThumbStyle
    {
        public string Name = "", Genre = "", Note = "";
        public bool FromReference;

        // Subject
        public bool Cutout = true;          // cut the subject out and place it; otherwise use the whole picture
        public bool Zoom;                   // whole-picture styles: crop in on the face or subject
        public float SubjectCX = 0.68f;     // centre of the subject, 0 = left edge
        public float SubjectBottom = 1.02f; // bottom of the subject; past 1 runs off the bottom edge
        public float SubjectH = 0.9f;       // subject height as a share of the frame
        public float OutlineW = 0;          // white sticker outline, px at 1280×720
        public Color OutlineColour = Color.White;
        public Color Glow = Color.Empty;

        // Background and grade
        public BgMode Bg = BgMode.Original;
        public Color BgA = Color.Black, BgB = Color.Black;
        public float GradientAngle = 30;
        public float Sat = 1.15f, Contrast = 1.08f, Warm = 0, Vignette = 0, Darken = 0;
        public float[] RefMean, RefStd;     // per-channel colour statistics to match (reference styles)

        // Text
        public TextLook Text = TextLook.Outline;
        public RectangleF TextBox = RectangleF.Empty; // empty = the free side, opposite the subject
        public Color TextFill = Color.White, TextStroke = Color.Black, BoxColour = Color.Yellow;
        public float TextTilt = 0;
        public int MaxWords = 4;
        public float TextScale = 1;         // < 1 for small, understated text

        // Extras
        public bool Arrow, Circle, Frame, Letterbox;
        public Color Accent = Color.FromArgb(255, 222, 0);

        public ThumbStyle Clone()
        {
            var c = (ThumbStyle)MemberwiseClone();
            if (RefMean != null) { c.RefMean = (float[])RefMean.Clone(); c.RefStd = (float[])RefStd.Clone(); }
            return c;
        }

        /// <summary>A nearby variation: same look, different details. amount 0..1.</summary>
        public ThumbStyle Jitter(Random rnd, float amount)
        {
            var c = Clone();
            Func<float, float> j = range => (float)(rnd.NextDouble() * 2 - 1) * range * amount;
            if (rnd.NextDouble() < 0.35 * amount) c.Mirror();
            c.SubjectCX = Math.Max(0.15f, Math.Min(0.85f, c.SubjectCX + j(0.07f)));
            c.SubjectH = Math.Max(0.35f, Math.Min(1.25f, c.SubjectH * (1 + j(0.15f))));
            c.Sat = Math.Max(0.2f, c.Sat + j(0.2f));
            c.Contrast = Math.Max(0.8f, c.Contrast + j(0.1f));
            c.Warm += j(0.25f);
            c.TextTilt += j(3f);
            c.Vignette = Math.Max(0, c.Vignette + j(0.15f));
            if (rnd.NextDouble() < 0.4 * amount) c.Accent = StyleLibrary.Accents[rnd.Next(StyleLibrary.Accents.Length)];
            if (rnd.NextDouble() < 0.25 * amount && c.Text != TextLook.None)
            {
                var looks = new[] { TextLook.Outline, TextLook.Sticker, TextLook.Band, TextLook.Plain };
                c.Text = looks[rnd.Next(looks.Length)];
            }
            return c;
        }

        /// <summary>Swaps left and right: subject, text box and gradient.</summary>
        public void Mirror()
        {
            SubjectCX = 1 - SubjectCX;
            if (!TextBox.IsEmpty) TextBox = new RectangleF(1 - TextBox.Right, TextBox.Y, TextBox.Width, TextBox.Height);
            GradientAngle = 180 - GradientAngle;
            TextTilt = -TextTilt;
        }
    }

    /// <summary>Genre looks, each a recipe with built-in randomness so every call gives a different take.
    /// They describe common visual conventions; no real creator's thumbnail is copied.</summary>
    public static class StyleLibrary
    {
        public static readonly Color[] Accents =
        {
            Color.FromArgb(255, 222, 0), Color.FromArgb(255, 61, 61), Color.FromArgb(0, 229, 255), Color.FromArgb(57, 255, 20),
            Color.FromArgb(255, 64, 200), Color.FromArgb(255, 145, 0), Color.White
        };

        public class Genre
        {
            public string Name, Note;
            public Func<Random, ThumbStyle> Make;
        }

        static Color Pick(Random r, params Color[] c) { return c[r.Next(c.Length)]; }
        static float Range(Random r, float a, float b) { return a + (float)r.NextDouble() * (b - a); }
        static bool Coin(Random r, double p) { return r.NextDouble() < p; }

        /// <summary>A fresh style from a genre, labelled with its name and note.</summary>
        public static ThumbStyle Make(Genre g, Random r) { var s = g.Make(r); s.Genre = g.Name; s.Name = g.Name; if (s.Note.Length == 0) s.Note = g.Note; return s; }

        public static readonly List<Genre> Genres = new List<Genre>
        {
            new Genre { Name = "Gaming", Note = "Neon gradient, big cut-out with a glow, loud tilted text.", Make = r => new ThumbStyle {
                Bg = BgMode.Gradient, BgA = Pick(r, Color.FromArgb(88, 24, 196), Color.FromArgb(10, 30, 120), Color.FromArgb(150, 0, 90)), BgB = Pick(r, Color.FromArgb(0, 200, 255), Color.FromArgb(255, 0, 140), Color.FromArgb(0, 0, 0)),
                GradientAngle = Range(r, 0, 360), SubjectCX = Range(r, 0.62f, 0.74f), SubjectH = Range(r, 0.95f, 1.15f), SubjectBottom = 1.08f,
                OutlineW = 0, Glow = Pick(r, Color.FromArgb(0, 229, 255), Color.FromArgb(255, 64, 200), Color.FromArgb(57, 255, 20)),
                Sat = 1.35f, Contrast = 1.15f, Text = TextLook.Outline, TextFill = Pick(r, Color.FromArgb(255, 222, 0), Color.White, Color.FromArgb(57, 255, 20)), TextTilt = Range(r, -6, -2), MaxWords = 3 } },
            new Genre { Name = "Tech review", Note = "Dark, clean and minimal: the product or face on a dark backdrop, 1–3 crisp words.", Make = r => new ThumbStyle {
                Bg = Coin(r, 0.5) ? BgMode.DarkBlur : BgMode.Gradient, BgA = Color.FromArgb(12, 12, 16), BgB = Pick(r, Color.FromArgb(30, 34, 48), Color.FromArgb(10, 40, 60)), GradientAngle = 90,
                SubjectCX = Range(r, 0.6f, 0.7f), SubjectH = Range(r, 0.75f, 0.92f), SubjectBottom = Range(r, 0.92f, 1.02f), Sat = 1.05f, Contrast = 1.12f, Vignette = 0.3f,
                Text = TextLook.Plain, TextFill = Color.White, MaxWords = 3, Accent = Pick(r, Color.FromArgb(0, 229, 255), Color.FromArgb(255, 145, 0)), Frame = false } },
            new Genre { Name = "Vlog", Note = "The real moment, warm and bright, with short handwritten-feel text in a corner.", Make = r => new ThumbStyle {
                Cutout = false, Zoom = Coin(r, 0.5), Bg = BgMode.Original, Sat = 1.2f, Warm = Range(r, 0.25f, 0.5f), Contrast = 1.05f,
                Text = Coin(r, 0.5) ? TextLook.Plain : TextLook.Sticker, TextFill = Color.White, BoxColour = Pick(r, Color.White, Color.FromArgb(255, 222, 0)), TextScale = 0.75f, MaxWords = 4,
                TextBox = Coin(r, 0.5) ? new RectangleF(0.04f, 0.62f, 0.55f, 0.3f) : new RectangleF(0.04f, 0.06f, 0.55f, 0.3f) } },
            new Genre { Name = "Finance", Note = "Money colours and a big number: green or red, an arrow showing the change.", Make = r => new ThumbStyle {
                Bg = BgMode.Gradient, BgA = Pick(r, Color.FromArgb(0, 60, 30), Color.FromArgb(10, 10, 10)), BgB = Pick(r, Color.FromArgb(0, 160, 70), Color.FromArgb(120, 0, 0)), GradientAngle = Range(r, 20, 70),
                SubjectCX = Range(r, 0.66f, 0.76f), SubjectH = Range(r, 0.85f, 1.0f), OutlineW = 8, Sat = 1.1f,
                Text = TextLook.Outline, TextFill = Pick(r, Color.FromArgb(57, 255, 20), Color.White, Color.FromArgb(255, 222, 0)), MaxWords = 3, Arrow = true, Accent = Color.FromArgb(57, 255, 20) } },
            new Genre { Name = "Cooking", Note = "Close, juicy and warm: fill the frame with the food, a bright label on top.", Make = r => new ThumbStyle {
                Cutout = false, Zoom = true, Bg = BgMode.Original, Sat = 1.4f, Warm = Range(r, 0.3f, 0.6f), Contrast = 1.1f,
                Text = TextLook.Sticker, BoxColour = Pick(r, Color.FromArgb(255, 222, 0), Color.White, Color.FromArgb(255, 61, 61)), TextFill = Color.Black, TextTilt = Range(r, -5, 5), MaxWords = 3,
                TextBox = new RectangleF(Range(r, 0.04f, 0.3f), 0.06f, 0.6f, 0.3f) } },
            new Genre { Name = "Education", Note = "Light, friendly backdrop, presenter on one side, clear dark text and a pointer.", Make = r => new ThumbStyle {
                Bg = BgMode.Gradient, BgA = Pick(r, Color.FromArgb(255, 244, 214), Color.FromArgb(220, 236, 255), Color.FromArgb(226, 250, 232)), BgB = Color.White, GradientAngle = 90,
                SubjectCX = Range(r, 0.24f, 0.32f), SubjectH = Range(r, 0.85f, 0.98f), OutlineW = 6, Sat = 1.05f,
                Text = TextLook.Plain, TextFill = Color.FromArgb(20, 20, 30), MaxWords = 4, Arrow = Coin(r, 0.6), Accent = Pick(r, Color.FromArgb(255, 61, 61), Color.FromArgb(58, 134, 255)) } },
            new Genre { Name = "Fitness", Note = "Gritty black and white with one strong colour, big bold claim.", Make = r => new ThumbStyle {
                Bg = BgMode.Duotone, BgA = Color.FromArgb(8, 8, 8), BgB = Color.FromArgb(235, 235, 235), SubjectCX = Range(r, 0.62f, 0.72f), SubjectH = Range(r, 0.95f, 1.1f), SubjectBottom = 1.05f,
                Sat = 1.15f, Contrast = 1.25f, Vignette = 0.4f, Text = TextLook.Outline, TextFill = Pick(r, Color.FromArgb(255, 40, 40), Color.FromArgb(255, 222, 0)), MaxWords = 3, TextTilt = Range(r, -4, 0) } },
            new Genre { Name = "Travel", Note = "Let the place sell it: vivid full scene, small subject, title across the sky.", Make = r => new ThumbStyle {
                Cutout = false, Bg = BgMode.Original, Sat = 1.35f, Contrast = 1.1f, Warm = Range(r, 0, 0.3f),
                Text = TextLook.Outline, TextFill = Color.White, TextBox = new RectangleF(0.05f, 0.05f, 0.9f, 0.28f), MaxWords = 4 } },
            new Genre { Name = "Reaction", Note = "Shocked face huge and close, darkened background with a coloured glow, circle on the detail.", Make = r => new ThumbStyle {
                Bg = BgMode.DarkBlur, Darken = 0.35f, SubjectCX = Range(r, 0.64f, 0.74f), SubjectH = Range(r, 1.1f, 1.3f), SubjectBottom = 1.15f,
                Glow = Pick(r, Color.FromArgb(255, 40, 40), Color.FromArgb(255, 222, 0)), OutlineW = 6, Sat = 1.3f, Contrast = 1.15f, Vignette = 0.35f,
                Text = TextLook.Outline, TextFill = Color.FromArgb(255, 222, 0), MaxWords = 2, Circle = true, Accent = Color.FromArgb(255, 40, 40) } },
            new Genre { Name = "Mystery", Note = "Cold, dark and desaturated, heavy vignette, short red text.", Make = r => new ThumbStyle {
                Bg = BgMode.Duotone, BgA = Color.FromArgb(4, 8, 20), BgB = Color.FromArgb(120, 150, 190), SubjectCX = Range(r, 0.6f, 0.7f), SubjectH = Range(r, 0.85f, 1.0f),
                Sat = 0.5f, Contrast = 1.2f, Vignette = 0.7f, Text = TextLook.Plain, TextFill = Color.FromArgb(230, 30, 30), MaxWords = 3 } },
            new Genre { Name = "Comedy", Note = "Bright candy colours, thick white sticker outline, playful tilt.", Make = r => new ThumbStyle {
                Bg = BgMode.Gradient, BgA = Pick(r, Color.FromArgb(255, 222, 0), Color.FromArgb(255, 120, 200), Color.FromArgb(0, 220, 200)), BgB = Pick(r, Color.FromArgb(255, 90, 90), Color.FromArgb(120, 80, 255)),
                GradientAngle = Range(r, 0, 360), SubjectCX = Range(r, 0.6f, 0.72f), SubjectH = Range(r, 0.9f, 1.05f), OutlineW = 16, Sat = 1.3f,
                Text = TextLook.Outline, TextFill = Color.White, TextTilt = Range(r, -8, 8), MaxWords = 3 } },
            new Genre { Name = "Tutorial", Note = "Show the thing: blurred-dark scene, text band, arrow and circle on what matters.", Make = r => new ThumbStyle {
                Cutout = Coin(r, 0.5), Bg = BgMode.DarkBlur, Darken = 0.2f, SubjectCX = 0.7f, SubjectH = 0.85f, OutlineW = 8,
                Text = TextLook.Band, TextFill = Color.FromArgb(255, 222, 0), MaxWords = 4, Arrow = true, Circle = true, Accent = Color.FromArgb(255, 61, 61) } },
            new Genre { Name = "Music", Note = "Two-colour duotone poster look, minimal type.", Make = r => {
                var pairs = new[] { new[] { Color.FromArgb(40, 0, 80), Color.FromArgb(255, 90, 160) }, new[] { Color.FromArgb(0, 30, 60), Color.FromArgb(0, 230, 200) }, new[] { Color.FromArgb(60, 0, 0), Color.FromArgb(255, 200, 60) } };
                var p = pairs[r.Next(pairs.Length)];
                return new ThumbStyle { Cutout = Coin(r, 0.5), Bg = BgMode.Duotone, BgA = p[0], BgB = p[1], SubjectCX = 0.5f, SubjectH = 0.95f,
                    Text = TextLook.Plain, TextFill = Color.White, TextScale = 0.7f, MaxWords = 2, TextBox = new RectangleF(0.06f, 0.7f, 0.6f, 0.22f) }; } },
            new Genre { Name = "Cinematic", Note = "Film look: teal-orange grade, letterbox bars, small understated title.", Make = r => new ThumbStyle {
                Cutout = false, Zoom = Coin(r, 0.4), Bg = BgMode.Original, Sat = 0.95f, Warm = 0.3f, Contrast = 1.15f, Vignette = 0.35f, Letterbox = true,
                Text = TextLook.Plain, TextFill = Color.White, TextScale = 0.6f, MaxWords = 3, TextBox = new RectangleF(0.08f, 0.62f, 0.6f, 0.2f) } },
            new Genre { Name = "Versus", Note = "Split in two colours with the subject in the middle: a comparison at a glance.", Make = r => new ThumbStyle {
                Bg = BgMode.Split, BgA = Pick(r, Color.FromArgb(230, 40, 40), Color.FromArgb(255, 140, 0)), BgB = Pick(r, Color.FromArgb(30, 100, 255), Color.FromArgb(20, 20, 20)),
                SubjectCX = 0.5f, SubjectH = Range(r, 0.85f, 1.0f), OutlineW = 10, Sat = 1.2f,
                Text = TextLook.Outline, TextFill = Color.White, MaxWords = 3, TextBox = new RectangleF(0.05f, 0.05f, 0.9f, 0.26f) } },
        };

        public static IEnumerable<string> Names { get { return Genres.Select(g => g.Name); } }
    }

    /// <summary>Reads the look of someone else's thumbnail so it can be applied to the user's picture: where the subject
    /// sits and how big it is (Lite model), where the text is, its colours (OCR boxes), how plain or blurred the
    /// background is, and the overall colour statistics for a grade match. Their pixels are never reused.</summary>
    public static class StyleReader
    {
        const int W = ThumbAnalyzer.W, H = ThumbAnalyzer.H;

        public static ThumbStyle Read(Bitmap reference, string name, Func<bool> cancelled)
        {
            var s = new ThumbStyle { Name = name, Genre = "Reference", FromReference = true, Sat = 1, Contrast = 1, OutlineW = 0 };
            using (var canvas = ThumbAnalyzer.ToCanvas(reference))
            {
                float[] alpha = null;
                try { Memory.RunStarting(); alpha = BackgroundRemover.Alpha(canvas, BgModels.Lite, BgPrecision.Automatic, false, cancelled, null); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { }
                finally { Memory.ReleaseAfterRun(); }

                Rectangle subj = Rectangle.Empty; float area = 0;
                if (alpha != null)
                {
                    int minX = W, minY = H, maxX = -1, maxY = -1, n = 0;
                    for (int y = 0; y < H; y += 2) for (int x = 0; x < W; x += 2)
                            if (alpha[y * W + x] > 0.5f) { n++; if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
                    area = n * 4f / (W * H);
                    if (area > 0.02f && area < 0.8f) subj = Rectangle.FromLTRB(minX, minY, maxX + 2, maxY + 2);
                }
                if (subj.IsEmpty) { s.Cutout = false; s.Note = "Whole-scene picture"; }
                else
                {
                    s.SubjectCX = (subj.X + subj.Width / 2f) / W;
                    s.SubjectH = subj.Height / (float)H;
                    s.SubjectBottom = subj.Bottom / (float)H + (subj.Bottom >= H - 4 ? 0.04f : 0);
                }

                // Background: how busy and how colourful, outside the subject.
                double edges, bgSat, bgLum, bgVar; Color left, right;
                Background(canvas, alpha, out edges, out bgSat, out bgLum, out bgVar, out left, out right);
                if (s.Cutout)
                {
                    if (bgVar < 900 && edges < 0.04) { s.Bg = BgMode.Gradient; s.BgA = left; s.BgB = right; s.GradientAngle = 0; }
                    else if (bgSat < 0.08 && bgLum < 0.35) { s.Bg = BgMode.Duotone; s.BgA = Color.FromArgb(6, 6, 10); s.BgB = Color.FromArgb(200, 200, 205); }
                    else if (edges < 0.07) s.Bg = bgLum < 0.3 ? BgMode.DarkBlur : BgMode.Blur;
                    else s.Bg = BgMode.Original;
                    if (s.Bg == BgMode.DarkBlur) s.Darken = 0.3f;
                    s.OutlineW = Outlined(canvas, alpha) ? 10 : 0;
                }

                // Colour statistics for the grade match.
                ChannelStats(canvas, out s.RefMean, out s.RefStd);
                if (cancelled()) throw new OperationCanceledException();

                // Text: position, size and colours from OCR word boxes.
                List<OcrBox> words = null;
                try { words = Ocr.Words(canvas, Ocr.Engine(null)).Where(w => w.Text.Any(char.IsLetterOrDigit)).ToList(); }
                catch (Exception) { }
                if (words == null || words.Count == 0) s.Text = TextLook.None;
                else
                {
                    var box = words.Select(w => w.Rect).Aggregate(RectangleF.Union);
                    box.Inflate(box.Height * 0.15f, box.Height * 0.15f);
                    s.TextBox = new RectangleF(Math.Max(0, box.X / W), Math.Max(0, box.Y / H), Math.Min(1, box.Width / W), Math.Min(1, box.Height / H));
                    s.MaxWords = Math.Max(1, Math.Min(6, words.Count));
                    Color fill, stroke; bool boxed;
                    TextColours(canvas, words, out fill, out stroke, out boxed);
                    s.TextFill = fill; s.TextStroke = stroke;
                    if (boxed) { s.Text = TextLook.Sticker; s.BoxColour = stroke; }
                    else s.Text = Lum(stroke) < 0.25 && Lum(fill) > 0.45 ? TextLook.Outline : TextLook.Plain;
                }
                s.Note = (s.Cutout ? "Subject " + (s.SubjectCX < 0.42f ? "on the left" : s.SubjectCX > 0.58f ? "on the right" : "in the centre") + ", " + (int)(s.SubjectH * 100) + "% of the height" : "Whole scene") +
                         ", " + (s.Bg == BgMode.Gradient ? "plain colour background" : s.Bg == BgMode.Blur || s.Bg == BgMode.DarkBlur ? "blurred background" : s.Bg == BgMode.Duotone ? "dark mono background" : "full background") +
                         (s.Text == TextLook.None ? ", no text" : ", text " + (s.TextBox.Y < 0.35f ? "at the top" : s.TextBox.Bottom > 0.7f ? "at the bottom" : "in the middle")) + ".";
            }
            return s;
        }

        static double Lum(Color c) { return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255; }

        static unsafe void Background(Bitmap b, float[] alpha, out double edges, out double sat, out double lum, out double variance, out Color left, out Color right)
        {
            var bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            long n = 0, e = 0; double s = 0, l = 0, sum = 0, sum2 = 0;
            long[] lc = new long[4], rc = new long[4];
            try
            {
                for (int y = 2; y < H - 2; y += 4)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride, below = row + 2 * bd.Stride;
                    for (int x = 2; x < W - 2; x += 4)
                    {
                        if (alpha != null && alpha[y * W + x] > 0.3f) continue;
                        int bl = row[x * 3], g = row[x * 3 + 1], r = row[x * 3 + 2];
                        int v = (r * 77 + g * 150 + bl * 29) >> 8;
                        int vr = (row[(x + 2) * 3 + 2] * 77 + row[(x + 2) * 3 + 1] * 150 + row[(x + 2) * 3] * 29) >> 8;
                        int vb = (below[x * 3 + 2] * 77 + below[x * 3 + 1] * 150 + below[x * 3] * 29) >> 8;
                        if (Math.Abs(v - vr) + Math.Abs(v - vb) > 40) e++;
                        int mx = Math.Max(r, Math.Max(g, bl)), mn = Math.Min(r, Math.Min(g, bl));
                        s += mx == 0 ? 0 : (mx - mn) / (double)mx; l += v / 255.0; sum += v; sum2 += v * v; n++;
                        var acc = x < W / 2 ? lc : rc; acc[0] += r; acc[1] += g; acc[2] += bl; acc[3]++;
                    }
                }
            }
            finally { b.UnlockBits(bd); }
            n = Math.Max(1, n);
            edges = (double)e / n; sat = s / n; lum = l / n; variance = sum2 / n - (sum / n) * (sum / n);
            left = lc[3] > 0 ? Color.FromArgb((int)(lc[0] / lc[3]), (int)(lc[1] / lc[3]), (int)(lc[2] / lc[3])) : Color.Black;
            right = rc[3] > 0 ? Color.FromArgb((int)(rc[0] / rc[3]), (int)(rc[1] / rc[3]), (int)(rc[2] / rc[3])) : left;
        }

        // A bright ring just outside the subject mask means a sticker-style outline.
        static unsafe bool Outlined(Bitmap b, float[] alpha)
        {
            if (alpha == null) return false;
            float[] grown = BackgroundRemover.Box(alpha, W, H, 8);
            var bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int ring = 0, bright = 0;
            try
            {
                for (int y = 0; y < H; y += 3)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < W; x += 3)
                    {
                        int k = y * W + x;
                        if (alpha[k] < 0.3f && grown[k] > 0.12f) { ring++; if (row[x * 3] > 225 && row[x * 3 + 1] > 225 && row[x * 3 + 2] > 225) bright++; }
                    }
                }
            }
            finally { b.UnlockBits(bd); }
            return ring > 50 && bright > ring * 0.45;
        }

        internal static unsafe void ChannelStats(Bitmap b, out float[] mean, out float[] std)
        {
            mean = new float[3]; std = new float[3];
            var sum = new double[3]; var sum2 = new double[3]; long n = 0;
            int w = b.Width, h = b.Height;
            var bd = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < h; y += 3)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < w; x += 3) { for (int c = 0; c < 3; c++) { double v = row[x * 3 + c]; sum[c] += v; sum2[c] += v * v; } n++; }
                }
            }
            finally { b.UnlockBits(bd); }
            for (int c = 0; c < 3; c++) { mean[c] = (float)(sum[c] / n); std[c] = (float)Math.Sqrt(Math.Max(1, sum2[c] / n - mean[c] * mean[c])); }
        }

        // The two commonest colours inside the word boxes: the brighter/more saturated one is the fill, the other the
        // outline or the box behind it. If the darker colour fills most of the box evenly it's a sticker label.
        static unsafe void TextColours(Bitmap b, List<OcrBox> words, out Color fill, out Color stroke, out bool boxed)
        {
            var counts = new Dictionary<int, int>();
            var bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int total = 0;
            try
            {
                foreach (var w in words)
                {
                    var r = Rectangle.Intersect(Rectangle.Round(w.Rect), new Rectangle(0, 0, W, H));
                    for (int y = r.Top; y < r.Bottom; y += 2)
                    {
                        byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                        for (int x = r.Left; x < r.Right; x += 2)
                        {
                            int key = ((row[x * 3 + 2] >> 5) << 6) | ((row[x * 3 + 1] >> 5) << 3) | (row[x * 3] >> 5);
                            int c; counts.TryGetValue(key, out c); counts[key] = c + 1; total++;
                        }
                    }
                }
            }
            finally { b.UnlockBits(bd); }
            Func<int, Color> col = k => Color.FromArgb(((k >> 6) & 7) * 34 + 12, ((k >> 3) & 7) * 34 + 12, (k & 7) * 34 + 12);
            var top = counts.OrderByDescending(kv => kv.Value).Take(4).ToList();
            if (top.Count == 0) { fill = Color.White; stroke = Color.Black; boxed = false; return; }
            Func<Color, double> pop = c => Lum(c) + (Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B))) / 255.0;
            var a = col(top[0].Key); var bb = top.Count > 1 ? col(top[1].Key) : Color.Black;
            if (pop(a) >= pop(bb)) { fill = a; stroke = bb; } else { fill = bb; stroke = a; }
            boxed = top[0].Value > total * 0.55 && col(top[0].Key) == stroke && Lum(stroke) > 0.2;
            if (Lum(fill) < 0.15 && Lum(stroke) < 0.15) fill = Color.White;
        }
    }
}
