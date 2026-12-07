using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

namespace Konbini.Conversion
{
    public enum ImagePageSize { A4, Letter, FitImage }

    public class ImagePdfOptions
    {
        public ImagePageSize Size = ImagePageSize.A4;
        public float Margin = 18;  // points
        public int Quality = 90;   // for images that have to be re-encoded
    }

    /// <summary>Builds a PDF with one image per page, written straight to disk so long batches don't fill memory.
    /// JPEGs are embedded unchanged (no quality loss) unless they need rotating (EXIF) or are CMYK. Other formats
    /// become JPEG if they look like photos, or lossless Flate otherwise (screenshots and scans of text stay sharp).
    /// Transparency is flattened onto white; multi-page TIFFs and animated GIFs use their first frame.</summary>
    public static class ImagePdf
    {
        public const float A4W = 595.28f, A4H = 841.89f, LetterW = 612f, LetterH = 792f;

        internal sealed class Prepared { public byte[] Data; public string Filter, ColorSpace; public int W, H; }

        public static void Write(IList<string> images, string dst, ImagePdfOptions o, Func<bool> cancelled, Action<int> progress)
        {
            using (var w = new Writer(dst))
            {
                for (int i = 0; i < images.Count; i++)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    Prepared p;
                    try { p = Prepare(images[i], o.Quality); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { throw new InvalidDataException(Path.GetFileName(images[i]) + ": " + (ex is OutOfMemoryException || ex is ArgumentException ? "not a readable image (it may be damaged)" : ex.Message), ex); }
                    w.AddImagePage(p, o);
                    if (progress != null) progress(i + 1);
                }
                w.Finish();
            }
        }

        internal static Prepared Prepare(string path, int quality)
        {
            byte[] bytes = File.ReadAllBytes(path);
            bool jpeg = bytes.Length > 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
            if (jpeg)
            {
                using (var ms = new MemoryStream(bytes))
                using (var img = Image.FromStream(ms, false, false))
                {
                    bool cmyk = (img.Flags & ((int)ImageFlags.ColorSpaceCmyk | (int)ImageFlags.ColorSpaceYcck)) != 0;
                    if (!cmyk && ImageUtil.Orientation(img) == RotateFlipType.RotateNoneFlipNone)
                        return new Prepared
                        {
                            Data = bytes, Filter = "DCTDecode", W = img.Width, H = img.Height,
                            ColorSpace = (img.Flags & (int)ImageFlags.ColorSpaceGray) != 0 || img.PixelFormat == PixelFormat.Format8bppIndexed ? "DeviceGray" : "DeviceRGB"
                        };
                }
            }
            using (var src = ImageUtil.Load(path)) // applies EXIF rotation
            using (var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.White); g.DrawImage(src, 0, 0, src.Width, src.Height); }
                if (jpeg || PdfCompress.LooksLikePhoto(bmp))
                    return new Prepared { Data = ImageConv.JpegBytes(bmp, quality), Filter = "DCTDecode", ColorSpace = "DeviceRGB", W = bmp.Width, H = bmp.Height };
                return new Prepared { Data = PdfCompress.Zlib(Rgb(bmp)), Filter = "FlateDecode", ColorSpace = "DeviceRGB", W = bmp.Width, H = bmp.Height };
            }
        }

        private static unsafe byte[] Rgb(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var outp = new byte[(long)w * h * 3];
            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    byte* row = (byte*)bd.Scan0 + (long)y * bd.Stride;
                    long d = (long)y * w * 3;
                    for (int x = 0; x < w; x++, d += 3) { outp[d] = row[x * 3 + 2]; outp[d + 1] = row[x * 3 + 1]; outp[d + 2] = row[x * 3]; }
                }
            }
            finally { bmp.UnlockBits(bd); }
            return outp;
        }

        /// <summary>Page size (points) and where the image goes on it: fitted inside the margins and centred. A4 and
        /// Letter turn landscape for wide images. "Fit to image" makes the page the image's shape at 150 dpi, kept
        /// between about 4 and 24 inches on the long side.</summary>
        public static void Layout(int pxW, int pxH, ImagePdfOptions o, out float pageW, out float pageH, out RectangleF draw)
        {
            float m = Math.Max(0, o.Margin);
            if (o.Size == ImagePageSize.FitImage)
            {
                float w = pxW * 72f / 150, h = pxH * 72f / 150, longSide = Math.Max(w, h);
                float s = longSide < 300 ? 300 / longSide : longSide > 1728 ? 1728 / longSide : 1;
                w *= s; h *= s;
                pageW = w + 2 * m; pageH = h + 2 * m;
                draw = new RectangleF(m, m, w, h);
                return;
            }
            float a = o.Size == ImagePageSize.Letter ? LetterW : A4W, b = o.Size == ImagePageSize.Letter ? LetterH : A4H;
            bool landscape = pxW > pxH;
            pageW = landscape ? b : a; pageH = landscape ? a : b;
            float boxW = pageW - 2 * m, boxH = pageH - 2 * m;
            float scale = Math.Min(boxW / pxW, boxH / pxH);
            float dw = pxW * scale, dh = pxH * scale;
            draw = new RectangleF((pageW - dw) / 2, (pageH - dh) / 2, dw, dh);
        }

        private sealed class Writer : IDisposable
        {
            private readonly FileStream fs;
            private readonly List<long> offsets = new List<long> { 0 };
            private readonly List<int> pages = new List<int>();
            private const int PagesNum = 1;

            public Writer(string path)
            {
                fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
                Raw("%PDF-1.4\n%âãÏÓ\n");
                offsets.Add(0); // page tree, written last
            }

            private static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
            private void Raw(string s) { var b = Encoding.GetEncoding(28591).GetBytes(s); fs.Write(b, 0, b.Length); }
            private int Begin() { offsets.Add(fs.Position); int n = offsets.Count - 1; Raw(n + " 0 obj\n"); return n; }

            private int Stream(string dict, byte[] data)
            {
                int n = Begin();
                Raw("<< " + dict + " /Length " + data.Length + " >>\nstream\n");
                fs.Write(data, 0, data.Length);
                Raw("\nendstream\nendobj\n");
                return n;
            }

            public void AddImagePage(Prepared p, ImagePdfOptions o)
            {
                float pw, ph; RectangleF r;
                Layout(p.W, p.H, o, out pw, out ph, out r);
                int img = Stream("/Type /XObject /Subtype /Image /Width " + p.W + " /Height " + p.H + " /ColorSpace /" + p.ColorSpace +
                                 " /BitsPerComponent 8 /Filter /" + p.Filter, p.Data);
                int content = Stream("", Encoding.ASCII.GetBytes("q " + F(r.Width) + " 0 0 " + F(r.Height) + " " + F(r.X) + " " + F(ph - r.Bottom) + " cm /Im0 Do Q"));
                int page = Begin();
                Raw("<< /Type /Page /Parent " + PagesNum + " 0 R /MediaBox [0 0 " + F(pw) + " " + F(ph) + "] /Resources << /XObject << /Im0 " + img +
                    " 0 R >> >> /Contents " + content + " 0 R >>\nendobj\n");
                pages.Add(page);
            }

            public void Finish()
            {
                if (pages.Count == 0) throw new InvalidDataException("No images to add.");
                offsets[PagesNum] = fs.Position;
                var kids = new StringBuilder();
                foreach (int p in pages) kids.Append(p).Append(" 0 R ");
                Raw(PagesNum + " 0 obj\n<< /Type /Pages /Kids [" + kids + "] /Count " + pages.Count + " >>\nendobj\n");
                int catalog = Begin(); Raw("<< /Type /Catalog /Pages " + PagesNum + " 0 R >>\nendobj\n");
                int info = Begin(); Raw("<< /Producer (Konbini) >>\nendobj\n");
                long xref = fs.Position;
                var sb = new StringBuilder("xref\n0 " + offsets.Count + "\n0000000000 65535 f \n");
                for (int i = 1; i < offsets.Count; i++) sb.Append(offsets[i].ToString("D10")).Append(" 00000 n \n");
                sb.Append("trailer\n<< /Size " + offsets.Count + " /Root " + catalog + " 0 R /Info " + info + " 0 R >>\nstartxref\n" + xref + "\n%%EOF\n");
                Raw(sb.ToString());
                fs.Flush(true);
            }

            public void Dispose() { fs.Dispose(); }
        }
    }
}
