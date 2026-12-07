using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Konbini.Conversion
{
    public class OcrLanguage
    {
        public string Tag, Name;
        public override string ToString() { return Name; }
    }

    public class OcrPage { public string Text; public int Words; }
    public class OcrBox { public string Text; public RectangleF Rect; }

    /// <summary>Reads text with Windows' built-in OCR (Windows.Media.Ocr). Images are read directly; PDF pages are
    /// rendered at 300 dpi first. The languages are the Windows language packs that include OCR.</summary>
    public static class Ocr
    {
        public const int PdfDpi = 300;

        /// <summary>Installed OCR languages, the user's preferred one first. Empty if none is installed.</summary>
        public static List<OcrLanguage> Languages()
        {
            var list = OcrEngine.AvailableRecognizerLanguages.Select(l => new OcrLanguage { Tag = l.LanguageTag, Name = l.NativeName == l.DisplayName ? l.DisplayName : l.DisplayName + " (" + l.NativeName + ")" }).ToList();
            try
            {
                var preferred = OcrEngine.TryCreateFromUserProfileLanguages();
                if (preferred != null)
                {
                    var tag = preferred.RecognizerLanguage.LanguageTag;
                    var first = list.FirstOrDefault(l => l.Tag == tag);
                    if (first != null) { list.Remove(first); list.Insert(0, first); }
                }
            }
            catch (Exception) { }
            return list;
        }

        public static OcrEngine Engine(string tag)
        {
            OcrEngine e = null;
            try { e = !string.IsNullOrEmpty(tag) ? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language(tag)) : OcrEngine.TryCreateFromUserProfileLanguages(); }
            catch (Exception) { }
            if (e == null) throw new InvalidOperationException("Windows has no text recognition for this language. Add a language with \"Optical character recognition\" in Settings > Time & language > Language & region.");
            return e;
        }

        /// <summary>Reads every page of an image or PDF. progress(pageDone, pageCount).</summary>
        public static List<OcrPage> Read(string path, OcrEngine engine, Func<bool> cancelled, Action<int, int> progress)
        {
            var pages = new List<OcrPage>();
            FileKind kind = null;
            try { kind = FileDetector.Detect(path); } catch (Exception) { }
            if (kind != null && kind.Category == Category.Pdf)
            {
                Windows.Data.Pdf.PdfDocument doc;
                try { doc = WinRT.Await(Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(WinRT.Open(path))); }
                catch (Exception ex) { throw new InvalidDataException("Couldn't open the PDF (it may be damaged or password-protected). " + ex.Message); }
                for (uint i = 0; i < doc.PageCount; i++)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    using (var page = doc.GetPage(i))
                    using (var stream = new InMemoryRandomAccessStream())
                    {
                        double scale = PdfDpi / 96.0;
                        double longPx = Math.Max(page.Size.Width, page.Size.Height) * scale;
                        if (longPx > OcrEngine.MaxImageDimension) scale *= OcrEngine.MaxImageDimension / longPx;
                        var opts = new Windows.Data.Pdf.PdfPageRenderOptions
                        {
                            DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale),
                            DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale),
                            BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
                        };
                        WinRT.Await(page.RenderToStreamAsync(stream, opts));
                        stream.Seek(0);
                        var dec = WinRT.Await(BitmapDecoder.CreateAsync(stream));
                        using (var sb = WinRT.Await(dec.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)))
                            pages.Add(Recognize(engine, sb));
                    }
                    if (progress != null) progress((int)i + 1, (int)doc.PageCount);
                }
                return pages;
            }
            // Images: loaded with EXIF rotation applied, and scaled down if larger than OCR accepts.
            Bitmap bmp;
            try { bmp = ImageUtil.Load(path); }
            catch (Exception ex) { throw new InvalidDataException(ex is OutOfMemoryException || ex is ArgumentException ? "Not a readable image (it may be damaged)." : ex.Message); }
            using (bmp)
            {
                Bitmap use = bmp;
                int max = (int)OcrEngine.MaxImageDimension;
                if (bmp.Width > max || bmp.Height > max)
                {
                    double s = (double)max / Math.Max(bmp.Width, bmp.Height);
                    use = ImageUtil.Resize(bmp, Math.Max(1, (int)(bmp.Width * s)), Math.Max(1, (int)(bmp.Height * s)));
                }
                // Tiny images (a cropped word or two) read better enlarged; OCR wants letters at least ~20 px tall.
                else if (Math.Max(bmp.Width, bmp.Height) < 800)
                {
                    double s = Math.Min(3.0, 800.0 / Math.Max(bmp.Width, bmp.Height));
                    use = ImageUtil.Resize(bmp, (int)(bmp.Width * s), (int)(bmp.Height * s));
                }
                try
                {
                    byte[] png;
                    using (var ms = new MemoryStream()) { use.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
                    using (var stream = WinRT.FromBytes(png))
                    {
                        var dec = WinRT.Await(BitmapDecoder.CreateAsync(stream));
                        using (var sb = WinRT.Await(dec.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)))
                            pages.Add(Recognize(engine, sb));
                    }
                }
                finally { if (use != bmp) use.Dispose(); }
            }
            if (progress != null) progress(1, 1);
            return pages;
        }

        /// <summary>Every recognised word with its box, in the bitmap's pixel coordinates.</summary>
        public static List<OcrBox> Words(Bitmap bmp, OcrEngine engine)
        {
            var list = new List<OcrBox>();
            byte[] png;
            using (var ms = new MemoryStream()) { bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
            using (var stream = WinRT.FromBytes(png))
            {
                var dec = WinRT.Await(BitmapDecoder.CreateAsync(stream));
                using (var sb = WinRT.Await(dec.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)))
                {
                    var result = WinRT.Await(engine.RecognizeAsync(sb));
                    foreach (var line in result.Lines)
                        foreach (var w in line.Words)
                            list.Add(new OcrBox { Text = w.Text, Rect = new RectangleF((float)w.BoundingRect.X, (float)w.BoundingRect.Y, (float)w.BoundingRect.Width, (float)w.BoundingRect.Height) });
                }
            }
            return list;
        }

        private static OcrPage Recognize(OcrEngine engine, SoftwareBitmap sb)
        {
            var result = WinRT.Await(engine.RecognizeAsync(sb));
            var lines = new List<KeyValuePair<string, RectangleF>>();
            int words = 0;
            foreach (var line in result.Lines)
            {
                float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
                foreach (var w in line.Words)
                {
                    var rc = w.BoundingRect; words++;
                    l = Math.Min(l, (float)rc.X); t = Math.Min(t, (float)rc.Y); r = Math.Max(r, (float)(rc.X + rc.Width)); b = Math.Max(b, (float)(rc.Y + rc.Height));
                }
                if (line.Words.Count == 0) continue;
                lines.Add(new KeyValuePair<string, RectangleF>(line.Text, RectangleF.FromLTRB(l, t, r, b)));
            }
            return new OcrPage { Text = Arrange(lines), Words = words };
        }

        /// <summary>Joins OCR lines into text: a blank line between paragraphs, where the gap above a line is clearly
        /// bigger than usual or it starts a new column. Lines come in Windows' reading order.</summary>
        public static string Arrange(List<KeyValuePair<string, RectangleF>> lines)
        {
            if (lines.Count == 0) return "";
            var heights = lines.Select(x => x.Value.Height).OrderBy(h => h).ToList();
            float lineH = Math.Max(1, heights[heights.Count / 2]);
            var gaps = new List<float>();
            for (int i = 1; i < lines.Count; i++) { float g = lines[i].Value.Top - lines[i - 1].Value.Bottom; if (g > 0) gaps.Add(g); }
            gaps.Sort();
            float usual = gaps.Count > 0 ? gaps[(gaps.Count - 1) / 2] : lineH * 0.4f; // lower median: with few lines, one paragraph gap mustn't count as usual
            float paragraphGap = Math.Max(usual * 1.8f, lineH * 0.9f);
            var sb = new StringBuilder(lines[0].Key);
            for (int i = 1; i < lines.Count; i++)
            {
                var prev = lines[i - 1].Value; var cur = lines[i].Value;
                float gap = cur.Top - prev.Bottom;
                bool newBlock = gap > paragraphGap || cur.Top < prev.Top - lineH; // big gap, or jumped back up (next column)
                sb.Append(newBlock ? "\r\n\r\n" : "\r\n").Append(lines[i].Key);
            }
            return sb.ToString();
        }

        /// <summary>All pages as one text, with a page marker between pages when there's more than one.</summary>
        public static string Join(List<OcrPage> pages)
        {
            if (pages.Count == 1) return pages[0].Text;
            var sb = new StringBuilder();
            for (int i = 0; i < pages.Count; i++)
            {
                if (i > 0) sb.Append("\r\n\r\n");
                sb.Append("--- Page ").Append(i + 1).Append(" ---\r\n");
                sb.Append(pages[i].Text.Length > 0 ? pages[i].Text : "(no text found)");
            }
            return sb.ToString();
        }
    }
}
