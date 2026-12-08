using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Text;

namespace Konbini.Icons
{
    public enum IconShape { Square, Rounded, Circle }

    public class IconOptions
    {
        public bool Fill;                         // crop to fill the square, instead of fitting all of it inside
        public IconShape Shape = IconShape.Square;
        public int PaddingPercent;                // space around the picture, 0–40
        public Color? Background;                 // null = transparent
        public bool Trim = true;                  // cut off empty (transparent or flat) edges first
        // Text mode: used when there's no picture.
        public string Text;
        public Color TextColour = Color.White;
    }

    /// <summary>Square icons at any size from a picture or from a few letters: a 1024 px master is built once
    /// (trim, fit or fill, padding, background, antialiased shape mask), then scaled down in steps, with a little
    /// sharpening at the smallest sizes so they don't go soft.</summary>
    public static class IconMaker
    {
        public const int Master = 1024;
        public static readonly int[] IcoSizes = { 16, 24, 32, 48, 64, 128, 256 };
        public static readonly int[] FaviconIcoSizes = { 16, 32, 48 };
        public static readonly int[] PngSizes = { 16, 32, 48, 64, 128, 256, 512, 1024 };

        public static Bitmap MakeMaster(Bitmap src, IconOptions o)
        {
            var m = new Bitmap(Master, Master, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(m))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                if (o.Background.HasValue) using (var b = new SolidBrush(o.Background.Value)) g.FillRectangle(b, 0, 0, Master, Master);
                float pad = Master * Math.Max(0, Math.Min(40, o.PaddingPercent)) / 100f;
                // A circle's corners are cut away: keep the picture inside the circle unless it fills.
                if (o.Shape == IconShape.Circle && !o.Fill) pad = Math.Max(pad, Master * 0.08f);
                var inner = new RectangleF(pad, pad, Master - 2 * pad, Master - 2 * pad);
                if (src != null)
                {
                    var crop = o.Trim ? Content(src) : new Rectangle(0, 0, src.Width, src.Height);
                    if (crop.Width < 1 || crop.Height < 1) crop = new Rectangle(0, 0, src.Width, src.Height);
                    RectangleF from = crop, to = inner;
                    float ar = crop.Width / (float)crop.Height;
                    if (o.Fill)
                    {
                        if (ar > 1) { float w = crop.Height; from = new RectangleF(crop.X + (crop.Width - w) / 2, crop.Y, w, crop.Height); }
                        else { float h = crop.Width; from = new RectangleF(crop.X, crop.Y + (crop.Height - h) / 2, crop.Width, h); }
                    }
                    else if (ar > 1) { float h = inner.Width / ar; to = new RectangleF(inner.X, inner.Y + (inner.Height - h) / 2, inner.Width, h); }
                    else { float w = inner.Height * ar; to = new RectangleF(inner.X + (inner.Width - w) / 2, inner.Y, w, inner.Height); }
                    using (var ia = new ImageAttributes()) { ia.SetWrapMode(WrapMode.TileFlipXY); g.DrawImage(src, Rectangle.Round(to), from.X, from.Y, from.Width, from.Height, GraphicsUnit.Pixel, ia); }
                }
                else DrawLetters(g, o.Text ?? "", o.TextColour, inner);
            }
            if (o.Shape != IconShape.Square) Mask(m, o.Shape);
            return m;
        }

        static void DrawLetters(Graphics g, string text, Color colour, RectangleF box)
        {
            text = text.Trim();
            if (text.Length == 0) return;
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            using (var family = new FontFamily("Segoe UI"))
            using (var path = new GraphicsPath())
            using (var fmt = new StringFormat(StringFormat.GenericTypographic))
            {
                path.AddString(text, family, (int)FontStyle.Bold, 400, PointF.Empty, fmt);
                var b = path.GetBounds();
                if (b.Width < 1 || b.Height < 1) return;
                // Letters fill about 62% of the box: big, with breathing room.
                float k = Math.Min(box.Width * 0.62f / b.Width, box.Height * 0.62f / b.Height);
                using (var mx = new Matrix())
                {
                    mx.Translate(box.X + box.Width / 2, box.Y + box.Height / 2);
                    mx.Scale(k, k);
                    mx.Translate(-(b.X + b.Width / 2), -(b.Y + b.Height / 2));
                    path.Transform(mx);
                }
                using (var br = new SolidBrush(colour)) g.FillPath(br, path);
            }
        }

        // Multiplies alpha by an antialiased rounded-square or circle shape.
        static unsafe void Mask(Bitmap m, IconShape shape)
        {
            using (var mask = new Bitmap(Master, Master, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(mask))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                    var r = new RectangleF(0, 0, Master, Master);
                    if (shape == IconShape.Circle) g.FillEllipse(Brushes.White, r);
                    else using (var p = Theme.RoundRect(r, Master * 0.22f)) g.FillPath(Brushes.White, p);
                }
                var a = m.LockBits(new Rectangle(0, 0, Master, Master), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                var b = mask.LockBits(new Rectangle(0, 0, Master, Master), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < Master; y++)
                    {
                        byte* ra = (byte*)a.Scan0 + y * a.Stride, rb = (byte*)b.Scan0 + y * b.Stride;
                        for (int x = 0; x < Master; x++) ra[x * 4 + 3] = (byte)(ra[x * 4 + 3] * rb[x * 4 + 3] / 255);
                    }
                }
                finally { m.UnlockBits(a); mask.UnlockBits(b); }
            }
        }

        /// <summary>The part of the picture that isn't empty edge: transparent, or the same flat colour as the corners.</summary>
        public static unsafe Rectangle Content(Bitmap src)
        {
            int w = src.Width, h = src.Height;
            using (var c = new Bitmap(src))
            {
                var d = c.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    byte* p0 = (byte*)d.Scan0; int stride = d.Stride;
                    Func<int, int, int> px = (x, y) => *(int*)(p0 + y * stride + x * 4);
                    int corner = px(0, 0);
                    bool flatCorners = new[] { px(w - 1, 0), px(0, h - 1), px(w - 1, h - 1) }.All(v => Near(v, corner));
                    Func<int, bool> empty = v => ((v >> 24) & 255) < 16 || (flatCorners && Near(v, corner));
                    int top = 0, bottom = h - 1, left = 0, right = w - 1;
                    Func<int, bool> rowEmpty = y => { for (int x = 0; x < w; x++) if (!empty(px(x, y))) return false; return true; };
                    Func<int, bool> colEmpty = x => { for (int y = top; y <= bottom; y++) if (!empty(px(x, y))) return false; return true; };
                    while (top < bottom && rowEmpty(top)) top++;
                    while (bottom > top && rowEmpty(bottom)) bottom--;
                    while (left < right && colEmpty(left)) left++;
                    while (right > left && colEmpty(right)) right--;
                    if (top >= bottom || left >= right) return new Rectangle(0, 0, w, h);
                    return Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
                }
                finally { c.UnlockBits(d); }
            }
        }

        static bool Near(int a, int b)
        {
            for (int s = 0; s < 32; s += 8) if (Math.Abs(((a >> s) & 255) - ((b >> s) & 255)) > 10) return false;
            return true;
        }

        /// <summary>One size from the master. Halves in steps (premultiplied, so edges get no dark fringe), then sharpens small sizes.</summary>
        public static Bitmap Scale(Bitmap master, int size)
        {
            Bitmap cur = master; bool own = false;
            while (cur.Width / 2 >= size * 2)
            {
                var half = Resize(cur, cur.Width / 2);
                if (own) cur.Dispose();
                cur = half; own = true;
            }
            var result = Resize(cur, size);
            if (own) cur.Dispose();
            if (size <= 48) Sharpen(result, size <= 24 ? 0.5f : 0.3f);
            return result;
        }

        static Bitmap Resize(Bitmap src, int size)
        {
            var o = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(o))
            using (var ia = new ImageAttributes())
            {
                g.CompositingMode = CompositingMode.SourceCopy; g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            var plain = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(plain)) { g.CompositingMode = CompositingMode.SourceCopy; g.DrawImageUnscaled(o, 0, 0); }
            o.Dispose();
            return plain;
        }

        // Unsharp mask on the colour channels with a 3×3 blur.
        static unsafe void Sharpen(Bitmap b, float amount)
        {
            int n = b.Width;
            var d = b.LockBits(new Rectangle(0, 0, n, n), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            try
            {
                var copy = new byte[d.Stride * n];
                System.Runtime.InteropServices.Marshal.Copy(d.Scan0, copy, 0, copy.Length);
                byte* p = (byte*)d.Scan0;
                for (int y = 1; y < n - 1; y++)
                    for (int x = 1; x < n - 1; x++)
                    {
                        int i = y * d.Stride + x * 4;
                        if (copy[i + 3] == 0) continue;
                        for (int c = 0; c < 3; c++)
                        {
                            int sum = 0;
                            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++) sum += copy[i + dy * d.Stride + dx * 4 + c];
                            float v = copy[i + c] + amount * (copy[i + c] - sum / 9f);
                            p[i + c] = (byte)Math.Max(0, Math.Min(255, v));
                        }
                    }
            }
            finally { b.UnlockBits(d); }
        }

        /// <summary>A copy on an opaque background (for apple-touch-icon, which iOS shows black where it's transparent).</summary>
        public static Bitmap Flatten(Bitmap b, Color bg)
        {
            var o = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(o)) { g.Clear(Color.FromArgb(255, bg.R, bg.G, bg.B)); g.DrawImageUnscaled(b, 0, 0); }
            return o;
        }

        public static byte[] Png(Bitmap b) { using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); return ms.ToArray(); } }

        /// <summary>A .ico with one PNG-compressed image per size (supported since Windows Vista and by every browser).</summary>
        public static byte[] Ico(Bitmap master, IList<int> sizes)
        {
            var images = sizes.Select(s => { using (var b = Scale(master, s)) return Png(b); }).ToList();
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Count);
                int offset = 6 + 16 * sizes.Count;
                for (int i = 0; i < sizes.Count; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(images[i].Length); w.Write(offset);
                    offset += images[i].Length;
                }
                foreach (var img in images) w.Write(img);
                w.Flush();
                return ms.ToArray();
            }
        }

        public const string Snippet =
            "<link rel=\"icon\" href=\"/favicon.ico\" sizes=\"any\">\r\n" +
            "<link rel=\"icon\" type=\"image/png\" sizes=\"32x32\" href=\"/favicon-32x32.png\">\r\n" +
            "<link rel=\"icon\" type=\"image/png\" sizes=\"16x16\" href=\"/favicon-16x16.png\">\r\n" +
            "<link rel=\"apple-touch-icon\" sizes=\"180x180\" href=\"/apple-touch-icon.png\">\r\n" +
            "<link rel=\"manifest\" href=\"/site.webmanifest\">\r\n";

        public static string Manifest(string name, Color theme)
        {
            string n = (name ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
            string hex = "#" + theme.R.ToString("X2") + theme.G.ToString("X2") + theme.B.ToString("X2");
            return "{\r\n  \"name\": \"" + n + "\",\r\n  \"short_name\": \"" + n + "\",\r\n  \"icons\": [\r\n" +
                "    { \"src\": \"/android-chrome-192x192.png\", \"sizes\": \"192x192\", \"type\": \"image/png\" },\r\n" +
                "    { \"src\": \"/android-chrome-512x512.png\", \"sizes\": \"512x512\", \"type\": \"image/png\" }\r\n  ],\r\n" +
                "  \"theme_color\": \"" + hex + "\",\r\n  \"background_color\": \"" + hex + "\",\r\n  \"display\": \"standalone\"\r\n}\r\n";
        }

        /// <summary>Writes the chosen sets into a new folder (never an existing one). Returns the files written.</summary>
        public static List<string> WriteAll(Bitmap master, string folder, bool ico, bool favicons, bool pngs, string siteName, Color themeColour, Func<bool> cancelled)
        {
            if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException("A folder with that name already exists.");
            Directory.CreateDirectory(folder);
            var files = new List<string>();
            Action<string, byte[]> write = (name, data) =>
            {
                if (cancelled != null && cancelled()) throw new OperationCanceledException();
                string path = Path.Combine(folder, name);
                File.WriteAllBytes(path, data); files.Add(path);
            };
            Action<string, int> png = (name, s) => { using (var b = Scale(master, s)) write(name, Png(b)); };
            if (ico) write("app.ico", Ico(master, IcoSizes));
            if (favicons)
            {
                write("favicon.ico", Ico(master, FaviconIcoSizes));
                png("favicon-16x16.png", 16); png("favicon-32x32.png", 32);
                using (var b = Scale(master, 180)) using (var f = Flatten(b, themeColour)) write("apple-touch-icon.png", Png(f));
                png("android-chrome-192x192.png", 192); png("android-chrome-512x512.png", 512);
                write("site.webmanifest", new UTF8Encoding(false).GetBytes(Manifest(siteName, themeColour)));
                write("favicon-snippet.html", new UTF8Encoding(false).GetBytes("<!-- Put these files at your site's root, and these lines inside <head>. -->\r\n" + Snippet));
            }
            if (pngs) foreach (int s in PngSizes) png("icon-" + s + ".png", s);
            return files;
        }
    }
}
