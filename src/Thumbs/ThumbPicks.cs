using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Konbini.Thumbs
{
    /// <summary>Real thumbnails the user chose for the feed view: YouTube videos picked by link, or their own images.
    /// YouTube thumbnails are fetched only when the user adds a link, from two fixed hosts, and kept in a local cache
    /// so the feed works offline afterwards. The list of picks is saved in the same folder.</summary>
    public static class ThumbPicks
    {
        const string ThumbHost = "i.ytimg.com", InfoHost = "www.youtube.com";
        const int MaxDownload = 4 * 1024 * 1024;
        public const int W = 640, H = 360;

        /// <summary>Test switch: use this folder instead of the per-user one.</summary>
        public static string RootOverride;

        public static string Dir
        {
            get
            {
                if (RootOverride != null) return RootOverride;
                string baseDir = AppInfo.Portable ? AppInfo.PortableDataDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Konbini");
                return Path.Combine(baseDir, "thumbnail-picks");
            }
        }
        static string ListFile { get { return Path.Combine(Dir, "picks.txt"); } }

        static readonly Regex IdIn = new Regex(@"(?:youtu\.be/|[?&]v=|/shorts/|/embed/|/live/|/v/)([A-Za-z0-9_-]{11})(?![A-Za-z0-9_-])", RegexOptions.Compiled);
        static readonly Regex BareId = new Regex(@"^[A-Za-z0-9_-]{11}$", RegexOptions.Compiled);

        /// <summary>Video IDs found in pasted text: one link (or bare ID) per line or separated by spaces. Duplicates removed.</summary>
        public static List<string> ParseIds(string text)
        {
            var ids = new List<string>();
            foreach (var part in (text ?? "").Split(new[] { ' ', '\t', '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = IdIn.Match(part);
                string id = m.Success ? m.Groups[1].Value : BareId.IsMatch(part) ? part : null;
                if (id != null && !ids.Contains(id)) ids.Add(id);
            }
            return ids;
        }

        /// <summary>The saved picks ("yt:ID" or "file:path"), oldest first.</summary>
        public static List<string> Saved()
        {
            try { return File.Exists(ListFile) ? File.ReadAllLines(ListFile, Encoding.UTF8).Where(l => l.StartsWith("yt:") || l.StartsWith("file:")).Distinct().ToList() : new List<string>(); }
            catch (IOException) { return new List<string>(); }
            catch (UnauthorizedAccessException) { return new List<string>(); }
        }

        public static void Save(IEnumerable<string> keys)
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllLines(ListFile, keys.Distinct().ToArray(), new UTF8Encoding(true));
        }

        /// <summary>Removes every pick and the cached YouTube thumbnails (the user's own images are never touched).</summary>
        public static void Clear()
        {
            if (!Directory.Exists(Dir)) return;
            foreach (var f in Directory.GetFiles(Dir, "yt-*.*")) try { File.Delete(f); } catch (IOException) { }
            try { File.Delete(ListFile); } catch (IOException) { }
        }

        /// <summary>Loads one pick. A YouTube one comes from the cache, downloading it first when <paramref name="allowDownload"/>.
        /// Returns null if a file pick has gone missing.</summary>
        public static ThumbSample Load(string key, bool allowDownload)
        {
            if (key.StartsWith("file:"))
            {
                string path = key.Substring(5);
                if (!File.Exists(path)) return null;
                Bitmap img;
                using (var src = LoadImage(File.ReadAllBytes(path))) img = Fit(src);
                return new ThumbSample { Image = img, Title = Path.GetFileNameWithoutExtension(path), Channel = "Your image", Meta = "", Length = "", AvatarColour = Color.FromArgb(120, 120, 120) };
            }
            string id = key.Substring(3);
            if (!BareId.IsMatch(id)) throw new InvalidDataException("Not a YouTube video ID: " + id);
            string jpg = Path.Combine(Dir, "yt-" + id + ".jpg"), info = Path.Combine(Dir, "yt-" + id + ".txt");
            if (!File.Exists(jpg))
            {
                if (!allowDownload) return null;
                Download(id, jpg, info);
            }
            string title = "YouTube video", channel = "";
            try { var lines = File.ReadAllLines(info, Encoding.UTF8); if (lines.Length > 0 && lines[0].Length > 0) title = lines[0]; if (lines.Length > 1) channel = lines[1]; }
            catch (IOException) { }
            Bitmap bmp;
            using (var src = LoadImage(File.ReadAllBytes(jpg))) bmp = Fit(src);
            int h = channel.Length > 0 ? channel.GetHashCode() : id.GetHashCode();
            return new ThumbSample { Image = bmp, Title = title, Channel = channel, Meta = "", Length = "", AvatarColour = Color.FromArgb(60 + (h & 0x7F), 60 + ((h >> 8) & 0x7F), 60 + ((h >> 16) & 0x7F)) };
        }

        /// <summary>The video's thumbnail from i.ytimg.com (same fixed host and checks as picks), not cached. For the YouTube Downloader.</summary>
        public static Bitmap FetchThumbnail(string id)
        {
            var data = FetchThumbnailBytes(id);
            return data == null ? null : LoadImage(data);
        }

        /// <summary>The largest thumbnail YouTube has for the video, as the original JPEG bytes (not re-encoded):
        /// maxresdefault (1280x720), then sddefault (640x480), then hqdefault (480x360). Null if none exists.</summary>
        public static byte[] FetchThumbnailBytes(string id)
        {
            if (!BareId.IsMatch(id ?? "")) throw new ArgumentException("Not a YouTube video ID.");
            foreach (var name in new[] { "maxresdefault.jpg", "sddefault.jpg", "hqdefault.jpg" })
            {
                byte[] data;
                try { data = Get("https://" + ThumbHost + "/vi/" + id + "/" + name, ThumbHost); }
                catch (WebException ex) { var r = ex.Response as HttpWebResponse; if (r == null || r.StatusCode != HttpStatusCode.NotFound) throw Friendly(ex); continue; }
                using (var img = LoadImage(data)) if (img.Width > 120) return data; // 120x90 is YouTube's "no image" placeholder
            }
            return null;
        }

        /// <summary>The video's title from YouTube's public oEmbed endpoint (fixed host), or null if it can't be read.</summary>
        public static string FetchTitle(string id)
        {
            if (!BareId.IsMatch(id ?? "")) return null;
            try
            {
                var json = Encoding.UTF8.GetString(Get("https://" + InfoHost + "/oembed?format=json&url=" + Uri.EscapeDataString("https://www.youtube.com/watch?v=" + id), InfoHost));
                object t;
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                string title = d != null && d.TryGetValue("title", out t) ? Clean(Convert.ToString(t)) : "";
                return title.Length > 0 ? title : null;
            }
            catch (Exception) { return null; }
        }

        static void Download(string id, string jpg, string info)
        {
            Directory.CreateDirectory(Dir);
            byte[] data = null;
            // maxresdefault is 1280x720 but missing for some older videos; hqdefault (480x360, letterboxed) always exists.
            foreach (var name in new[] { "maxresdefault.jpg", "hqdefault.jpg" })
            {
                try { data = Get("https://" + ThumbHost + "/vi/" + id + "/" + name, ThumbHost); break; }
                catch (WebException ex) { var r = ex.Response as HttpWebResponse; if (r == null || r.StatusCode != HttpStatusCode.NotFound) throw Friendly(ex); }
            }
            if (data == null) throw new InvalidDataException("No thumbnail found for video " + id + ". Check the link.");
            using (LoadImage(data)) { } // must decode before it's kept
            string tmp = jpg + ".tmp";
            File.WriteAllBytes(tmp, data);
            if (File.Exists(jpg)) File.Delete(jpg);
            File.Move(tmp, jpg);

            // Title and channel from YouTube's public oEmbed endpoint (no account or key). Optional: the card still works without it.
            try
            {
                var json = Encoding.UTF8.GetString(Get("https://" + InfoHost + "/oembed?format=json&url=" + Uri.EscapeDataString("https://www.youtube.com/watch?v=" + id), InfoHost));
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                object t, a;
                string title = d.TryGetValue("title", out t) ? Convert.ToString(t) : "", author = d.TryGetValue("author_name", out a) ? Convert.ToString(a) : "";
                File.WriteAllLines(info, new[] { Clean(title), Clean(author) }, new UTF8Encoding(true));
            }
            catch (Exception) { }
        }

        static string Clean(string s) { s = Regex.Replace(s ?? "", @"[\r\n\t]+", " ").Trim(); return s.Length > 150 ? s.Substring(0, 150) : s; }

        static Exception Friendly(WebException ex)
        {
            return new IOException(ex.Status == WebExceptionStatus.NameResolutionFailure || ex.Status == WebExceptionStatus.ConnectFailure
                ? "Couldn't reach YouTube. Check your internet connection." : "Couldn't download the thumbnail: " + ex.Message, ex);
        }

        // No internet (DNS, refused, timeout) becomes one friendly message; HTTP errors keep their own.
        static HttpWebResponse Respond(HttpWebRequest req)
        {
            try { return (HttpWebResponse)req.GetResponse(); }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.ProtocolError) throw;
                throw new IOException("Couldn't reach YouTube. Check your internet connection.", ex);
            }
        }

        // HTTPS GET from one fixed host; the final address after redirects must still be on that host. Size-limited.
        static byte[] Get(string url, string host)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 15000; req.ReadWriteTimeout = 15000; req.UserAgent = "Konbini";
            using (var resp = Respond(req))
            {
                if (resp.ResponseUri.Scheme != Uri.UriSchemeHttps || !string.Equals(resp.ResponseUri.Host, host, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The download was redirected somewhere unexpected, so it was stopped.");
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[65536]; int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > MaxDownload) throw new IOException("The download was unexpectedly large, so it was stopped.");
                    }
                    return ms.ToArray();
                }
            }
        }

        static Bitmap LoadImage(byte[] data)
        {
            try
            {
                using (var ms = new MemoryStream(data))
                using (var img = Image.FromStream(ms)) return new Bitmap(img);
            }
            catch (ArgumentException) { throw new InvalidDataException("That isn't a readable image."); }
        }

        /// <summary>Centre-crops to 16:9 (dropping the black bars hqdefault has) and scales to 640x360.</summary>
        public static Bitmap Fit(Bitmap src)
        {
            var crop = BarsRemoved(src);
            float target = 16f / 9f;
            if (crop.Width / (float)crop.Height > target) { int w = (int)(crop.Height * target); crop = new Rectangle(crop.X + (crop.Width - w) / 2, crop.Y, w, crop.Height); }
            else { int h = (int)(crop.Width / target); crop = new Rectangle(crop.X, crop.Y + (crop.Height - h) / 2, crop.Width, h); }
            var bmp = new Bitmap(W, H, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, W, H), crop, GraphicsUnit.Pixel);
            }
            return bmp;
        }

        // Rows at the top and bottom that are almost black all the way across (letterboxing).
        static Rectangle BarsRemoved(Bitmap b)
        {
            Func<int, bool> dark = y =>
            {
                for (int x = 0; x < b.Width; x += Math.Max(1, b.Width / 32)) { var c = b.GetPixel(x, y); if (c.R + c.G + c.B > 60) return false; }
                return true;
            };
            int top = 0, bottom = b.Height - 1;
            while (top < b.Height / 4 && dark(top)) top++;
            while (bottom > b.Height * 3 / 4 && dark(bottom)) bottom--;
            return new Rectangle(0, top, b.Width, bottom - top + 1);
        }
    }
}
