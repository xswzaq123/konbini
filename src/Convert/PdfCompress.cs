using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using Windows.Storage.Streams;

namespace Konbini.Conversion
{
    public enum PdfCompressLevel { Light, Recommended, Strong, Pages }

    public class PdfCompressResult
    {
        public int ImagesShrunk, StreamsCompressed, Pages;
    }

    /// <summary>Makes PDFs smaller. The normal levels copy the document object by object (bookmarks, links, forms and
    /// text all kept), leave unused objects behind, Flate-compress uncompressed streams and re-encode large photos as
    /// JPEG at a lower size and quality. Line art and screenshots are left alone, because JPEG would blur them.
    /// The Pages level renders every page to a JPEG instead: the smallest result, but text can no longer be selected.</summary>
    public static class PdfCompress
    {
        public static void Settings(PdfCompressLevel level, out int maxPx, out int quality)
        {
            switch (level)
            {
                case PdfCompressLevel.Light: maxPx = 3000; quality = 85; break;
                case PdfCompressLevel.Strong: maxPx = 1400; quality = 60; break;
                case PdfCompressLevel.Pages: maxPx = 0; quality = 70; break; // 150 dpi pages
                default: maxPx = 2000; quality = 75; break;
            }
        }

        public const int PageDpi = 150;

        /// <summary>Writes the compressed copy to dst (which must not exist). progress gets a count of images or pages done.</summary>
        public static PdfCompressResult Run(string src, string dst, PdfCompressLevel level, Func<bool> cancelled, Action<int> progress)
        {
            int maxPx, quality; Settings(level, out maxPx, out quality);
            var result = new PdfCompressResult();
            if (level == PdfCompressLevel.Pages) { RenderPages(src, dst, quality, result, cancelled, progress); return result; }
            var doc = PdfReader.Open(src);
            result.Pages = doc.PageCount;
            using (var w = new PdfMerge.MergeWriter(dst))
            {
                w.StripJunk = true;
                int seen = 0;
                w.StreamTransform = s =>
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    bool image = IsName(doc.Resolve(Get(s.Dict, "Subtype")), "Image");
                    PdfStream r = image ? ShrinkImage(doc, s, maxPx, quality) : CompressPlain(s);
                    if (r != null) { if (image) result.ImagesShrunk++; else result.StreamsCompressed++; }
                    if (image && progress != null) progress(++seen);
                    return r;
                };
                w.CopyWhole(doc, cancelled);
            }
            return result;
        }

        private static object Get(Dictionary<string, object> d, string key) { object o; return d.TryGetValue(key, out o) ? o : null; }
        private static bool IsName(object o, string name) { return o is PdfName && ((PdfName)o).Value == name; }
        private static long Long(object o) { return o is long ? (long)o : o is double ? (long)(double)o : 0; }

        // Uncompressed streams (content, fonts, metadata) get Flate. Returns null when there's nothing to gain.
        private static PdfStream CompressPlain(PdfStream s)
        {
            object f = Get(s.Dict, "Filter");
            if ((f != null && !(f is PdfNull)) || s.Data.Length < 256) return null;
            byte[] z = Zlib(s.Data);
            if (z.Length >= s.Data.Length * 0.95) return null;
            var d = new Dictionary<string, object>(s.Dict);
            d.Remove("DecodeParms");
            d["Filter"] = new PdfName("FlateDecode");
            return new PdfStream { Dict = d, Data = z };
        }

        internal static byte[] Zlib(byte[] data)
        {
            using (var ms = new MemoryStream())
            {
                ms.WriteByte(0x78); ms.WriteByte(0x9C);
                using (var ds = new DeflateStream(ms, CompressionMode.Compress, true)) ds.Write(data, 0, data.Length);
                uint a = 1, b = 0;
                foreach (byte x in data) { a = (a + x) % 65521; b = (b + a) % 65521; }
                uint ad = (b << 16) | a;
                ms.WriteByte((byte)(ad >> 24)); ms.WriteByte((byte)(ad >> 16)); ms.WriteByte((byte)(ad >> 8)); ms.WriteByte((byte)ad);
                return ms.ToArray();
            }
        }

        // Re-encodes a big 8-bit RGB or grey image as a smaller JPEG. Anything unusual (masks, CMYK, palettes, odd
        // filters, decode arrays) is left as it is. Returns null to keep the original.
        private static PdfStream ShrinkImage(PdfReader doc, PdfStream s, int maxPx, int quality)
        {
            try
            {
                var d = s.Dict;
                if (d.ContainsKey("Mask") || d.ContainsKey("Decode") || d.ContainsKey("Alternates")) return null;
                object im = doc.Resolve(Get(d, "ImageMask"));
                if (im is bool && (bool)im) return null;
                if (Long(doc.Resolve(Get(d, "BitsPerComponent"))) != 8) return null;
                int w = (int)Long(doc.Resolve(Get(d, "Width"))), h = (int)Long(doc.Resolve(Get(d, "Height")));
                if (w < 64 || h < 64 || (long)w * h < 200 * 200 || (long)w * h > 60000000) return null;
                int comps = Components(doc, doc.Resolve(Get(d, "ColorSpace")));
                if (comps != 1 && comps != 3) return null;

                object f = doc.Resolve(Get(d, "Filter"));
                if (f is List<object>) { var l = (List<object>)f; if (l.Count != 1) return null; f = doc.Resolve(l[0]); }
                bool dct = IsName(f, "DCTDecode") || IsName(f, "DCT"), flate = IsName(f, "FlateDecode") || IsName(f, "Fl"), none = f == null || f is PdfNull;
                if (!dct && !flate && !none) return null;

                int longSide = Math.Max(w, h);
                double scale = longSide > maxPx ? (double)maxPx / longSide : 1;
                // An existing JPEG that doesn't need shrinking is only re-encoded at quality below the Light level's;
                // otherwise re-encoding just loses detail for little gain.
                if (dct && scale >= 1 && quality >= 85) return null;

                Bitmap bmp = null;
                try
                {
                    if (dct)
                    {
                        using (var ms = new MemoryStream(s.Data))
                        using (var img = Image.FromStream(ms, false, false))
                        {
                            if (img.Width != w || img.Height != h) return null;
                            if ((img.Flags & (int)ImageFlags.ColorSpaceCmyk) != 0 || (img.Flags & (int)ImageFlags.ColorSpaceYcck) != 0) return null;
                            bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                            using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, w, h);
                        }
                    }
                    else
                    {
                        byte[] raw = flate ? doc.Decode(s) : s.Data;
                        if (raw.Length < (long)w * h * comps) return null;
                        bmp = FromRaw(raw, w, h, comps);
                        // Line art, charts and screenshots have few colours and blur badly as JPEG: leave them.
                        if (!LooksLikePhoto(bmp)) return null;
                    }
                    int nw = Math.Max(1, (int)Math.Round(w * scale)), nh = Math.Max(1, (int)Math.Round(h * scale));
                    byte[] jpeg;
                    if (scale < 1) using (var small = ImageUtil.Resize(bmp, nw, nh)) jpeg = ImageConv.JpegBytes(small, quality);
                    else jpeg = ImageConv.JpegBytes(bmp, quality);
                    if (jpeg.Length >= s.Data.Length * 0.9) return null; // not worth it
                    var nd = new Dictionary<string, object>(d);
                    nd.Remove("DecodeParms"); nd.Remove("Length");
                    nd["Filter"] = new PdfName("DCTDecode");
                    nd["Width"] = (long)nw; nd["Height"] = (long)nh;
                    nd["BitsPerComponent"] = 8L;
                    nd["ColorSpace"] = new PdfName("DeviceRGB");
                    return new PdfStream { Dict = nd, Data = jpeg };
                }
                finally { if (bmp != null) bmp.Dispose(); }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { return null; } // anything odd: keep the original image
        }

        private static int Components(PdfReader doc, object cs)
        {
            if (IsName(cs, "DeviceRGB") || IsName(cs, "RGB") || IsName(cs, "CalRGB")) return 3;
            if (IsName(cs, "DeviceGray") || IsName(cs, "G") || IsName(cs, "CalGray")) return 1;
            var l = cs as List<object>;
            if (l != null && l.Count >= 2)
            {
                var kind = doc.Resolve(l[0]);
                if (IsName(kind, "CalRGB")) return 3;
                if (IsName(kind, "CalGray")) return 1;
                if (IsName(kind, "ICCBased"))
                {
                    var icc = doc.Resolve(l[1]) as PdfStream;
                    long n = icc != null ? Long(doc.Resolve(Get(icc.Dict, "N"))) : 0;
                    return n == 3 || n == 1 ? (int)n : 0;
                }
            }
            return 0;
        }

        private static unsafe Bitmap FromRaw(byte[] raw, int w, int h, int comps)
        {
            var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            var bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < h; y++)
                {
                    byte* row = (byte*)bd.Scan0 + (long)y * bd.Stride;
                    int src = y * w * comps;
                    for (int x = 0; x < w; x++, src += comps)
                    {
                        byte r = raw[src], g = comps == 3 ? raw[src + 1] : r, b = comps == 3 ? raw[src + 2] : r;
                        row[x * 3] = b; row[x * 3 + 1] = g; row[x * 3 + 2] = r;
                    }
                }
            }
            finally { bmp.UnlockBits(bd); }
            return bmp;
        }

        // Samples a grid of pixels: photos and scans have many distinct colours, line art and screenshots few.
        internal static unsafe bool LooksLikePhoto(Bitmap bmp)
        {
            var seen = new HashSet<int>();
            var bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stepX = Math.Max(1, bmp.Width / 64), stepY = Math.Max(1, bmp.Height / 64), samples = 0;
                for (int y = 0; y < bmp.Height; y += stepY)
                {
                    byte* row = (byte*)bd.Scan0 + (long)y * bd.Stride;
                    for (int x = 0; x < bmp.Width; x += stepX, samples++) seen.Add(row[x * 3] | (row[x * 3 + 1] << 8) | (row[x * 3 + 2] << 16));
                }
                return seen.Count > Math.Min(600, samples / 4);
            }
            finally { bmp.UnlockBits(bd); }
        }

        // Every page rendered by Windows at 150 dpi and stored as one JPEG.
        private static void RenderPages(string src, string dst, int quality, PdfCompressResult result, Func<bool> cancelled, Action<int> progress)
        {
            Windows.Data.Pdf.PdfDocument doc;
            try { doc = WinRT.Await(Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(WinRT.Open(src))); }
            catch (Exception ex) { throw new InvalidDataException("Couldn't open the PDF (it may be damaged or password-protected). " + ex.Message); }
            var pdf = new PdfWriter();
            for (uint i = 0; i < doc.PageCount; i++)
            {
                if (cancelled != null && cancelled()) throw new OperationCanceledException();
                using (var page = doc.GetPage(i))
                using (var stream = new InMemoryRandomAccessStream())
                {
                    // Size is in 1/96 inch. Very large pages are capped so one page can't need gigabytes.
                    double dpi = PageDpi, longIn = Math.Max(page.Size.Width, page.Size.Height) / 96.0;
                    if (longIn * dpi > 4000) dpi = 4000 / longIn;
                    var opts = new Windows.Data.Pdf.PdfPageRenderOptions
                    {
                        DestinationWidth = (uint)Math.Max(1, page.Size.Width * dpi / 96),
                        DestinationHeight = (uint)Math.Max(1, page.Size.Height * dpi / 96),
                        BitmapEncoderId = Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,
                        BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                    };
                    WinRT.Await(page.RenderToStreamAsync(stream, opts));
                    using (var ms = new MemoryStream(WinRT.ReadAll(stream)))
                    using (var img = Image.FromStream(ms))
                    using (var bmp = new Bitmap(img))
                    {
                        pdf.AddJpegPage(ImageConv.JpegBytes(bmp, quality), bmp.Width, bmp.Height,
                            (float)(page.Size.Width * 0.75), (float)(page.Size.Height * 0.75));
                    }
                }
                result.Pages++;
                if (progress != null) progress((int)i + 1);
            }
            if (File.Exists(dst)) throw new IOException("The output file already exists.");
            pdf.Save(dst);
        }
    }
}
