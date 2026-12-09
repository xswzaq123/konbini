using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Konbini.BgRemove;
using Konbini.Conversion;

namespace Konbini.Thumbs
{
    public enum CheckLevel { Good, Tip, Problem }

    public class ThumbCheck
    {
        public CheckLevel Level;
        public string Title, Detail;
        public override string ToString() { return Level + ": " + Title; }
    }

    /// <summary>Everything the analyser learned about one thumbnail. Canvas is the image cropped to 16:9 at 1280×720;
    /// all positions are in Canvas pixels.</summary>
    public class ThumbReport : IDisposable
    {
        public string Path;
        public int SourceW, SourceH;
        public long FileBytes;
        public Bitmap Canvas;
        public float[] Alpha;                       // subject mask from the Lite model, 0..1 per Canvas pixel
        public Rectangle Subject = Rectangle.Empty; // bounding box of the confident subject
        public float SubjectArea;                   // share of the frame
        public List<Rectangle> Faces = new List<Rectangle>();
        public List<OcrBox> Words = new List<OcrBox>();
        public bool OcrAvailable = true;
        public double ReadableSmall = 1;            // share of words still read at 168×94
        public List<ThumbCheck> Checks = new List<ThumbCheck>();
        public int Score;
        public string Text { get { return string.Join(" ", Words.Select(w => w.Text)); } }
        public void Dispose() { if (Canvas != null) { Canvas.Dispose(); Canvas = null; } }
    }

    /// <summary>Thumbnail Helper's checks. Rules follow YouTube's own guidance (1280×720, 16:9, under 2 MB, the length
    /// badge covers the bottom-right corner) and common creator practice (one clear subject, big faces, 1–5 words that
    /// are readable at sidebar size, strong contrast). The score means "follows good practice", not a click prediction.</summary>
    public static class ThumbAnalyzer
    {
        public const int W = 1280, H = 720;
        public const int SmallW = 168, SmallH = 94;             // YouTube's "Up next" sidebar size
        public static readonly RectangleF BadgeZone = new RectangleF(W * 0.80f, H * 0.80f, W * 0.20f, H * 0.20f);

        public static ThumbReport Analyse(string path, Func<bool> cancelled)
        {
            var r = new ThumbReport { Path = path };
            bool ok = false;
            try { AnalyseInto(r, path, cancelled); ok = true; return r; }
            finally { if (!ok) r.Dispose(); }   // cancelled or failed: don't leak the canvas
        }

        private static void AnalyseInto(ThumbReport r, string path, Func<bool> cancelled)
        {
            r.FileBytes = new FileInfo(path).Length;
            using (var src = ImageUtil.Load(path))
            {
                r.SourceW = src.Width; r.SourceH = src.Height;
                r.Canvas = ToCanvas(src);
            }
            if (cancelled()) throw new OperationCanceledException();

            // Subject: the embedded Lite background model.
            try
            {
                Memory.RunStarting();
                r.Alpha = BackgroundRemover.Alpha(r.Canvas, BgModels.Lite, BgPrecision.Automatic, false, cancelled, null);
                FindSubject(r);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { r.Alpha = null; }
            finally { Memory.ReleaseAfterRun(); }
            if (cancelled()) throw new OperationCanceledException();

            // Faces: Windows' built-in detector.
            try { r.Faces = Faces(r.Canvas); } catch (Exception) { }

            // Text: Windows OCR at full size, then on a sidebar-sized copy to test readability.
            try
            {
                var engine = Ocr.Engine(null);
                r.Words = Ocr.Words(r.Canvas, engine).Where(w => w.Text.Any(char.IsLetterOrDigit)).ToList();
                if (r.Words.Count > 0)
                {
                    using (var small = Shrunk(r.Canvas))
                    {
                        var seen = new HashSet<string>(Ocr.Words(small, engine).Select(w => Norm(w.Text)), StringComparer.Ordinal);
                        var words = r.Words.Select(w => Norm(w.Text)).Where(t => t.Length > 1).ToList();
                        r.ReadableSmall = words.Count == 0 ? 1 : (double)words.Count(seen.Contains) / words.Count;
                    }
                }
            }
            catch (InvalidOperationException) { r.OcrAvailable = false; }
            if (cancelled()) throw new OperationCanceledException();

            Judge(r);
        }

        private static string Norm(string s) { return new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant(); }

        /// <summary>Centre crop to 16:9, scaled to 1280×720 (what YouTube shows).</summary>
        public static Bitmap ToCanvas(Bitmap src)
        {
            float target = 16f / 9, aspect = (float)src.Width / src.Height;
            RectangleF crop = aspect > target ? new RectangleF((src.Width - src.Height * target) / 2, 0, src.Height * target, src.Height)
                                              : new RectangleF(0, (src.Height - src.Width / target) / 2, src.Width, src.Width / target);
            var c = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(c))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.White);
                using (var ia = new ImageAttributes()) { ia.SetWrapMode(WrapMode.TileFlipXY); g.DrawImage(src, new Rectangle(0, 0, W, H), crop.X, crop.Y, crop.Width, crop.Height, GraphicsUnit.Pixel, ia); }
            }
            return c;
        }

        // Shrink to sidebar size and blow back up: the detail a viewer actually sees, at a size OCR can work with.
        private static Bitmap Shrunk(Bitmap canvas)
        {
            using (var s = new Bitmap(SmallW, SmallH))
            {
                using (var g = Graphics.FromImage(s)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(canvas, 0, 0, SmallW, SmallH); }
                var big = new Bitmap(SmallW * 5, SmallH * 5, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(big)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(s, 0, 0, big.Width, big.Height); }
                return big;
            }
        }

        private static void FindSubject(ThumbReport r)
        {
            int minX = W, minY = H, maxX = -1, maxY = -1, n = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                    if (r.Alpha[y * W + x] > 0.5f) { n++; if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
            r.SubjectArea = (float)n / (W * H);
            // Nothing found, or "everything" (the model couldn't separate anything): no clear subject.
            if (r.SubjectArea < 0.01f || r.SubjectArea > 0.85f) { r.Subject = Rectangle.Empty; return; }
            r.Subject = Rectangle.FromLTRB(minX, minY, maxX + 1, maxY + 1);
        }

        private static List<Rectangle> Faces(Bitmap canvas)
        {
            var list = new List<Rectangle>();
            if (!Windows.Media.FaceAnalysis.FaceDetector.IsSupported) return list;
            var det = WinRT.Await(Windows.Media.FaceAnalysis.FaceDetector.CreateAsync());
            try
            {
            byte[] png;
            using (var ms = new MemoryStream()) { canvas.Save(ms, ImageFormat.Png); png = ms.ToArray(); }
            using (var stream = WinRT.FromBytes(png))
            {
                var dec = WinRT.Await(Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(stream));
                using (var sb = WinRT.Await(dec.GetSoftwareBitmapAsync(Windows.Graphics.Imaging.BitmapPixelFormat.Gray8, Windows.Graphics.Imaging.BitmapAlphaMode.Ignore)))
                    foreach (var f in WinRT.Await(det.DetectFacesAsync(sb)))
                        list.Add(new Rectangle((int)f.FaceBox.X, (int)f.FaceBox.Y, (int)f.FaceBox.Width, (int)f.FaceBox.Height));
            }
            }
            finally { WinRT.Release(det); }
            return list.OrderByDescending(f => f.Width * f.Height).ToList();
        }

        // ---------- the checks ----------

        private static void Add(ThumbReport r, CheckLevel l, string title, string detail) { r.Checks.Add(new ThumbCheck { Level = l, Title = title, Detail = detail }); }

        private static void Judge(ThumbReport r)
        {
            // Size and format.
            double aspect = (double)r.SourceW / r.SourceH;
            if (Math.Abs(aspect - 16.0 / 9) > 0.02)
                Add(r, CheckLevel.Problem, "Not 16:9 (" + r.SourceW + "×" + r.SourceH + ")", "YouTube crops or adds bars. The versions below are cropped to 16:9; check nothing important was cut off.");
            else if (r.SourceW < 1280)
                Add(r, CheckLevel.Tip, "Smaller than 1280×720", "It's " + r.SourceW + "×" + r.SourceH + ", so it can look soft on TVs and big screens. Start from a bigger image if you can.");
            else Add(r, CheckLevel.Good, "Right shape and size", r.SourceW + "×" + r.SourceH + ", 16:9.");
            if (r.FileBytes > 2 * 1024 * 1024)
                Add(r, CheckLevel.Tip, "Over YouTube's 2 MB limit", "Exporting from here keeps it under 2 MB.");

            // Text.
            if (!r.OcrAvailable)
                Add(r, CheckLevel.Tip, "Text not checked", "Windows has no text recognition language installed, so text size and readability weren't checked.");
            else if (r.Words.Count == 0)
                Add(r, CheckLevel.Tip, "No text", "1–4 big words often say what the video is faster than the picture alone. Type some in the Text box to try it.");
            else
            {
                int words = r.Words.Count;
                if (words > 5) Add(r, CheckLevel.Problem, "Too many words (" + words + ")", "Viewers glance for under a second. Keep it to 1–5 words; let the title say the rest.");
                else Add(r, CheckLevel.Good, "Short text (" + words + " word" + (words == 1 ? "" : "s") + ")", "Quick to take in at a glance.");

                float h = Median(r.Words.Select(w => w.Rect.Height)) / H;
                if (h < 0.07f) Add(r, CheckLevel.Problem, "Text is small", "Letters are about " + Pct(h) + " of the height. Aim for 12% or more so it reads on a phone.");
                else if (h < 0.11f) Add(r, CheckLevel.Tip, "Text could be bigger", "Letters are about " + Pct(h) + " of the height; 12% or more reads best on phones.");
                else Add(r, CheckLevel.Good, "Big text", "Letters are about " + Pct(h) + " of the height.");

                if (r.ReadableSmall < 0.5) Add(r, CheckLevel.Problem, "Hard to read when small", "At the sidebar size (168×94) only " + Pct(r.ReadableSmall) + " of the words could be read. Use bigger, bolder letters.");
                else if (r.ReadableSmall < 0.8) Add(r, CheckLevel.Tip, "Partly readable when small", Pct(r.ReadableSmall) + " of the words survive at sidebar size. Bolder letters or an outline would help.");
                else Add(r, CheckLevel.Good, "Readable when small", "The text still reads at sidebar size.");

                double contrast = r.Words.Min(w => TextContrast(r.Canvas, Rectangle.Round(w.Rect)));
                if (contrast < 3) Add(r, CheckLevel.Problem, "Text blends into the background", "Contrast is " + contrast.ToString("0.0") + ":1. Add a dark outline, a shadow or a solid band behind it (aim for 4.5:1).");
                else if (contrast < 4.5) Add(r, CheckLevel.Tip, "Text contrast could be stronger", "Contrast is " + contrast.ToString("0.0") + ":1; an outline or shadow gets it above 4.5:1.");
                else Add(r, CheckLevel.Good, "Text stands out", "Contrast is " + contrast.ToString("0.0") + ":1.");

                if (r.Words.Any(w => w.Rect.IntersectsWith(BadgeZone)))
                    Add(r, CheckLevel.Problem, "Text under the length badge", "YouTube puts the video length (\"12:34\") in the bottom-right corner, covering part of your text. Move it.");
            }

            // Subject and faces.
            if (r.Faces.Count > 0)
            {
                float fh = (float)r.Faces[0].Height / H;
                if (fh < 0.15f) Add(r, CheckLevel.Tip, "Face is small", "The main face is " + Pct(fh) + " of the height. Faces around 25–40% catch the eye; try the Zoom in version.");
                else Add(r, CheckLevel.Good, "Clear face", "The main face is " + Pct(fh) + " of the height.");
                if (r.Faces.Count > 3) Add(r, CheckLevel.Tip, "Lots of faces (" + r.Faces.Count + ")", "One or two faces read better at small sizes than a crowd.");
                if (r.Faces.Any(f => f.IntersectsWith(Rectangle.Round(BadgeZone)))) Add(r, CheckLevel.Tip, "A face is under the length badge", "The bottom-right corner gets covered by the video length.");
            }
            else if (!r.Subject.IsEmpty)
            {
                if (r.SubjectArea < 0.08f) Add(r, CheckLevel.Tip, "Small subject", "The main subject fills " + Pct(r.SubjectArea) + " of the frame. Bigger subjects read better small; try Zoom in.");
                else Add(r, CheckLevel.Good, "Clear subject", "The main subject fills " + Pct(r.SubjectArea) + " of the frame.");
            }
            else Add(r, CheckLevel.Tip, "No clear main subject", "Thumbnails with one obvious subject (a face, a product, an object) are easier to read at a glance.");

            // Clutter, colour, edges.
            double clutter = EdgeDensity(r);
            if (clutter > 0.20) Add(r, CheckLevel.Problem, "Busy background", "Lots of detail competes with the subject. Try Subject pop, which darkens and softens the background.");
            else if (clutter > 0.12) Add(r, CheckLevel.Tip, "Background is a bit busy", "Softening or darkening it would make the subject stand out more.");
            else Add(r, CheckLevel.Good, "Clean background", "Nothing much competes with the subject.");

            double sat, light, spread, edge;
            Colour(r.Canvas, out sat, out light, out spread, out edge);
            if (sat < 0.22) Add(r, sat < 0.08 ? CheckLevel.Problem : CheckLevel.Tip, "Colours look dull", "Thumbnails sit next to very colourful ones. Punch up boosts colour and contrast.");
            if (light < 0.25) Add(r, CheckLevel.Tip, "Quite dark overall", "Dark thumbnails disappear in dark mode. Brighten it or add a light outline to the subject.");
            if (spread < 0.15) Add(r, spread < 0.06 ? CheckLevel.Problem : CheckLevel.Tip, "Flat contrast", "Little difference between light and dark areas; Punch up stretches it.");
            if (edge < 0.07) Add(r, CheckLevel.Tip, "Edges blend into dark mode", "The border is near-black, so it merges with YouTube's dark background.");
            else if (edge > 0.93) Add(r, CheckLevel.Tip, "Edges blend into light mode", "The border is near-white, so it merges with YouTube's white background.");
            if (sat >= 0.22 && light >= 0.25 && spread >= 0.15) Add(r, CheckLevel.Good, "Good colour and contrast", "Bright and lively enough to stand out.");

            int score = 100;
            foreach (var c in r.Checks) score -= c.Level == CheckLevel.Problem ? 15 : c.Level == CheckLevel.Tip ? 5 : 0;
            r.Score = Math.Max(0, Math.Min(100, score));
            r.Checks = r.Checks.OrderByDescending(c => (int)c.Level).ToList();
        }

        private static string Pct(double v) { return (int)Math.Round(v * 100) + "%"; }
        private static float Median(IEnumerable<float> v) { var l = v.OrderBy(x => x).ToList(); return l.Count == 0 ? 0 : l[l.Count / 2]; }

        private static double Lum(byte r, byte g, byte b)
        {
            Func<double, double> lin = c => { c /= 255; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); };
            return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
        }

        /// <summary>WCAG contrast between the two tones in a word's box (split by Otsu's threshold): letters vs. what's behind.</summary>
        public static unsafe double TextContrast(Bitmap bmp, Rectangle box)
        {
            box.Intersect(new Rectangle(0, 0, bmp.Width, bmp.Height));
            if (box.Width < 2 || box.Height < 2) return 21;
            var lums = new List<double>(box.Width * box.Height);
            var bd = bmp.LockBits(box, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < box.Height; y++)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < box.Width; x++) lums.Add(Lum(row[x * 3 + 2], row[x * 3 + 1], row[x * 3]));
                }
            }
            finally { bmp.UnlockBits(bd); }
            // Otsu on 64 bins.
            var hist = new int[64];
            foreach (var l in lums) hist[Math.Min(63, (int)(l * 64))]++;
            int total = lums.Count; double sumAll = 0; for (int i = 0; i < 64; i++) sumAll += i * hist[i];
            double sumB = 0, best = -1; int wB = 0, cut = 32;
            for (int t = 0; t < 64; t++)
            {
                wB += hist[t]; if (wB == 0) continue;
                int wF = total - wB; if (wF == 0) break;
                sumB += t * hist[t];
                double mB = sumB / wB, mF = (sumAll - sumB) / wF, between = (double)wB * wF * (mB - mF) * (mB - mF);
                if (between > best) { best = between; cut = t; }
            }
            double lo = 0, hi = 0; int nlo = 0, nhi = 0;
            foreach (var l in lums) { if ((int)(l * 64) <= cut) { lo += l; nlo++; } else { hi += l; nhi++; } }
            if (nlo == 0 || nhi == 0) return 1;
            lo /= nlo; hi /= nhi;
            return (hi + 0.05) / (lo + 0.05);
        }

        // Share of strong edges in the background (outside the subject), on a half-size grey copy.
        private static unsafe double EdgeDensity(ThumbReport r)
        {
            int w = W / 2, h = H / 2;
            var grey = new float[w * h];
            using (var half = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(half)) { g.InterpolationMode = InterpolationMode.HighQualityBilinear; g.DrawImage(r.Canvas, 0, 0, w, h); }
                var bd = half.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    for (int y = 0; y < h; y++) { byte* row = (byte*)bd.Scan0 + y * bd.Stride; for (int x = 0; x < w; x++) grey[y * w + x] = (row[x * 3] * 0.11f + row[x * 3 + 1] * 0.59f + row[x * 3 + 2] * 0.3f) / 255f; }
                }
                finally { half.UnlockBits(bd); }
            }
            int edges = 0, count = 0;
            for (int y = 1; y < h - 1; y++)
                for (int x = 1; x < w - 1; x++)
                {
                    if (r.Alpha != null && r.Alpha[(y * 2) * W + x * 2] > 0.3f) continue;
                    count++;
                    float gx = grey[y * w + x + 1] - grey[y * w + x - 1], gy = grey[(y + 1) * w + x] - grey[(y - 1) * w + x];
                    if (gx * gx + gy * gy > 0.01f) edges++;
                }
            return count == 0 ? 0 : (double)edges / count;
        }

        // Mean saturation and lightness, the spread of lightness, and the mean lightness of the outer border.
        private static unsafe void Colour(Bitmap bmp, out double sat, out double light, out double spread, out double edge)
        {
            double s = 0, l = 0, l2 = 0, e = 0; int n = 0, ne = 0;
            var bd = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < H; y += 2)
                {
                    byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                    for (int x = 0; x < W; x += 2)
                    {
                        int b = row[x * 3], g = row[x * 3 + 1], r = row[x * 3 + 2];
                        int mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
                        double li = (mx + mn) / 510.0;
                        s += mx == 0 ? 0 : (mx - mn) / (double)mx; l += li; l2 += li * li; n++;
                        if (x < W * 0.04 || x > W * 0.96 || y < H * 0.04 || y > H * 0.96) { e += li; ne++; }
                    }
                }
            }
            finally { bmp.UnlockBits(bd); }
            sat = s / n; light = l / n; spread = Math.Sqrt(Math.Max(0, l2 / n - light * light)); edge = ne == 0 ? 0.5 : e / ne;
        }
    }
}
