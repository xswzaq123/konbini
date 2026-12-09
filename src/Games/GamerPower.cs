using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Konbini.Conversion;

namespace Konbini.Games
{
    /// <summary>One free game (or DLC/loot) giveaway from the GamerPower feed.</summary>
    public class Giveaway
    {
        public int Id;
        public string Title = "", Worth = "", Type = "", Platforms = "", Description = "", Instructions = "", ThumbUrl = "", OpenUrl = "", PageUrl = "";
        public DateTime? Ends;       // as the feed gives it; null = no end date
        public DateTime Published;
        public int Users;
        /// <summary>Set when the giveaway has finished: it left the feed or its end date passed. From local history.</summary>
        public DateTime? EndedAt;
        public bool Ended { get { return EndedAt.HasValue; } }
        /// <summary>Not free yet: an announced giveaway (from Epic's own feed) that starts at StartsAt.</summary>
        public DateTime? StartsAt;
        public bool Upcoming { get { return StartsAt.HasValue; } }

        /// <summary>The site that hands out the key, when it isn't the store itself (Alienware Arena: a free account and reward
        /// points). Read from GamerPower's instructions. Such giveaways are listed under that site, not the store the key redeems on.</summary>
        public string Via
        {
            get { return ((Instructions ?? "") + " " + (Description ?? "")).IndexOf("Alienware", StringComparison.OrdinalIgnoreCase) >= 0 ? "Alienware Arena" : null; }
        }

        /// <summary>The worth as a number for sorting, 0 when it's "N/A".</summary>
        public double WorthValue
        {
            get { double d; return double.TryParse((Worth ?? "").Replace("$", "").Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0; }
        }

        /// <summary>The store part of the title, e.g. "Zi (Epic Games) Giveaway" -> "Zi".</summary>
        public string Name
        {
            get
            {
                var t = Title ?? "";
                if (t.EndsWith(" Giveaway", StringComparison.OrdinalIgnoreCase)) t = t.Substring(0, t.Length - 9);
                int p = t.LastIndexOf(" (", StringComparison.Ordinal);
                if (p > 0 && t.EndsWith(")")) t = t.Substring(0, p);
                return t.Trim();
            }
        }
    }

    /// <summary>Reads https://www.gamerpower.com/api/giveaways. Approved exception to the download rules: only on the user's
    /// click (opening the page or Refresh), only from www.gamerpower.com over HTTPS, size-limited; cover images come from the
    /// same host and must decode as images. Store links are opened in the user's browser, never fetched here.</summary>
    public static class GamerPower
    {
        public const string Host = "www.gamerpower.com";
        public const string FeedUrl = "https://www.gamerpower.com/api/giveaways";
        const int MaxFeed = 4 * 1024 * 1024, MaxImage = 2 * 1024 * 1024;

        /// <summary>Stores and platforms for the filter: label shown, the text to look for in the feed's "platforms", the
        /// badge text drawn on a tile, and the badge colour (each store's own brand colour; drawn, not a logo file).</summary>
        public static readonly string[][] Stores =
        {
            new[] { "Alienware Arena", "@Alienware Arena", "ALIENWARE", "#00B8D9" },   // "@" = matched on Giveaway.Via
            new[] { "Steam", "Steam", "STEAM", "#1A9FFF" },
            new[] { "Epic Games Store", "Epic Games Store", "EPIC", "#A855F7" },
            new[] { "GOG", "GOG", "GOG", "#86328A" },
            new[] { "Ubisoft", "Ubisoft", "UBISOFT", "#0070FF" },
            new[] { "EA app", "EA Games|Origin", "EA", "#FF4747" },
            new[] { "Battle.net", "Battle.net", "BATTLE.NET", "#148EFF" },
            new[] { "itch.io", "Itch.io", "ITCH.IO", "#FA5C5C" },
            new[] { "DRM-free", "DRM-Free", "DRM-FREE", "#0D9488" },
            new[] { "PlayStation", "PlayStation", "PLAYSTATION", "#0070D1" },
            new[] { "Xbox", "Xbox", "XBOX", "#107C10" },
            new[] { "Nintendo Switch", "Switch", "SWITCH", "#E60012" },
            new[] { "Android", "Android", "ANDROID", "#3DDC84" },
            new[] { "iPhone and iPad", "iOS", "IOS", "#0D96F6" },
            new[] { "VR", "VR", "VR", "#7C3AED" },
        };

        static readonly Dictionary<int, Bitmap> logos = new Dictionary<int, Bitmap>();

        /// <summary>File name key for a store's logo: the badge text, lower case, letters and digits only ("battlenet").</summary>
        public static string LogoKey(int i) { return new string(Stores[i][2].ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()); }

        /// <summary>The store's official logo if one was built in (assets\stores\&lt;key&gt;.png), else null. Cached; don't dispose.</summary>
        public static Bitmap Logo(int i)
        {
            lock (logos)
            {
                Bitmap b;
                if (logos.TryGetValue(i, out b)) return b;
                try
                {
                    using (var s = typeof(GamerPower).Assembly.GetManifestResourceStream("Konbini.store." + LogoKey(i) + ".png"))
                        if (s != null) using (var img = Image.FromStream(s)) b = new Bitmap(img);
                }
                catch (Exception) { b = null; }
                logos[i] = b;
                return b;
            }
        }

        /// <summary>Indexes into <see cref="Stores"/> of every store this giveaway is on, in table order.</summary>
        public static List<int> StoresOf(Giveaway g)
        {
            var r = new List<int>();
            for (int i = 0; i < Stores.Length; i++) if (OnStore(g, Stores[i][1])) r.Add(i);
            return r;
        }

        /// <summary>True when the giveaway is on any of the picked stores (labels); none picked = all.</summary>
        public static bool OnAny(Giveaway g, ICollection<string> labels)
        {
            if (labels == null || labels.Count == 0) return true;
            foreach (var s in Stores) if (labels.Contains(s[0]) && OnStore(g, s[1])) return true;
            return false;
        }

        /// <summary>Test switch: feed JSON to use instead of downloading.</summary>
        public static string FeedOverride;

        public static List<Giveaway> Fetch()
        {
            string json = FeedOverride;
            if (json == null)
            {
                try { json = Encoding.UTF8.GetString(Get(FeedUrl, MaxFeed)); }
                catch (WebException ex)
                {
                    var r = ex.Response as HttpWebResponse;
                    if (r != null && (int)r.StatusCode == 429) throw new IOException("GamerPower is getting too many requests right now. Try again in a minute.", ex);
                    if (ex.Status == WebExceptionStatus.NameResolutionFailure || ex.Status == WebExceptionStatus.ConnectFailure || ex.Status == WebExceptionStatus.Timeout)
                        throw new IOException("Couldn't reach GamerPower. Check your internet connection.", ex);
                    throw new IOException("Couldn't get the list of free games: " + ex.Message, ex);
                }
            }
            return Parse(json);
        }

        public static List<Giveaway> Parse(string json)
        {
            object root;
            try { root = Json.Parse(json); }
            catch (Exception ex) { throw new InvalidDataException("GamerPower sent something unexpected. Try again later.", ex); }
            var list = new List<Giveaway>();
            var arr = root as ArrayList;
            if (arr == null) return list;   // the API answers {"status":0,...} when nothing matches
            foreach (var o in arr)
            {
                var d = o as IDictionary<string, object>;
                if (d == null) continue;
                if (!string.Equals(S(d, "status"), "Active", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(S(d, "type"), "Other", StringComparison.OrdinalIgnoreCase)) continue;   // not games (e.g. GamerPower's own browser extension)
                var g = new Giveaway
                {
                    Title = S(d, "title"), Worth = S(d, "worth"), Type = S(d, "type"), Platforms = S(d, "platforms"),
                    Description = S(d, "description"), Instructions = S(d, "instructions"),
                    ThumbUrl = SafeUrl(S(d, "thumbnail")), OpenUrl = SafeUrl(S(d, "open_giveaway_url")), PageUrl = SafeUrl(S(d, "gamerpower_url")),
                    Ends = Date(S(d, "end_date")),
                };
                g.Published = Date(S(d, "published_date")) ?? DateTime.MinValue;
                int n; if (int.TryParse(S(d, "id"), out n)) g.Id = n;
                if (int.TryParse(S(d, "users"), out n)) g.Users = n;
                if (g.Title.Length == 0 || (g.OpenUrl.Length == 0 && g.PageUrl.Length == 0)) continue;
                list.Add(g);
            }
            return list;
        }

        /// <summary>True when the giveaway is for that store (label from <see cref="Stores"/>).</summary>
        public static bool OnStore(Giveaway g, string match)
        {
            if (string.IsNullOrEmpty(match)) return true;
            if (match.StartsWith("@")) return g.Via == match.Substring(1);
            if (g.Via != null) return false;   // e.g. an Alienware key for Steam is listed as Alienware, not Steam
            foreach (var m in match.Split('|'))
                foreach (var p in (g.Platforms ?? "").Split(','))
                {
                    var t = p.Trim();
                    if (m == "Switch" ? t.IndexOf("Switch", StringComparison.OrdinalIgnoreCase) >= 0
                        : m == "VR" ? t.Equals("VR", StringComparison.OrdinalIgnoreCase)
                        : t.StartsWith(m, StringComparison.OrdinalIgnoreCase)) return true;
                }
            return false;
        }

        /// <summary>A paid game (or DLC) that is free for a while; false for things that are free anyway (worth "N/A": playtests, betas, free-to-play).</summary>
        public static bool WasPaid(Giveaway g) { return g.WorthValue > 0; }

        public static bool IsGame(Giveaway g) { return !string.Equals(g.Type, "DLC", StringComparison.OrdinalIgnoreCase); }

        /// <summary>Only https links on GamerPower's own host are kept; everything else becomes "".</summary>
        public static string SafeUrl(string u) { return SafeUrlOn(u, Host); }

        /// <summary>Hosts covers may come from: GamerPower, and Epic's image CDN (for upcoming games).</summary>
        public static readonly string[] ImageHosts = { Host, EpicFree.ImageHost };
        /// <summary>Hosts a tile may open in the browser.</summary>
        public static readonly string[] OpenHosts = { Host, EpicFree.StoreHost };

        /// <summary>The link if it's https on one of the given hosts, else "".</summary>
        public static string SafeUrlOn(string u, params string[] hosts)
        {
            Uri uri;
            if (string.IsNullOrEmpty(u) || !Uri.TryCreate(u, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps) return "";
            foreach (var h in hosts) if (string.Equals(uri.Host, h, StringComparison.OrdinalIgnoreCase)) return uri.AbsoluteUri;
            return "";
        }

        /// <summary>Downloads a cover image (same host, size-limited, must decode). Null on any failure.</summary>
        public static Bitmap FetchImage(string url)
        {
            if (SafeUrlOn(url, ImageHosts).Length == 0) return null;
            try
            {
                var data = Get(url, MaxImage);
                using (var ms = new MemoryStream(data))
                using (var img = Image.FromStream(ms)) return new Bitmap(img);
            }
            catch (Exception) { return null; }
        }

        // No internet (DNS, refused, timeout) becomes one friendly message; HTTP errors keep their own.
        static HttpWebResponse Respond(HttpWebRequest req)
        {
            try { return (HttpWebResponse)req.GetResponse(); }
            catch (WebException ex)
            {
                if (ex.Status == WebExceptionStatus.ProtocolError) throw;
                throw new IOException("Couldn't reach GamerPower. Check your internet connection, then press Refresh.", ex);
            }
        }

        /// <summary>HTTPS GET; the final address after redirects must be on the same host as the request. Size-limited.</summary>
        internal static byte[] Get(string url, int max)
        {
            string host = new Uri(url).Host;
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 15000; req.ReadWriteTimeout = 15000; req.UserAgent = "Konbini";
            req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            using (var resp = Respond(req))
            {
                if (resp.ResponseUri.Scheme != Uri.UriSchemeHttps || !string.Equals(resp.ResponseUri.Host, host, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The request was redirected somewhere unexpected, so it was stopped.");
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[65536]; int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0)
                    {
                        ms.Write(buf, 0, n);
                        if (ms.Length > max) throw new IOException("The download was unexpectedly large, so it was stopped.");
                    }
                    return ms.ToArray();
                }
            }
        }

        // ---- history: the feed only lists live giveaways, so finished ones are remembered locally ----

        /// <summary>Test switch: the folder the history file goes in.</summary>
        public static string RootOverride;
        const int KeepDays = 30, MaxHistory = 400;

        static string HistoryPath
        {
            get
            {
                string dir = RootOverride ?? Path.Combine(AppInfo.Portable ? AppInfo.PortableDataDir
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Konbini"), "free-games");
                return Path.Combine(dir, "history.json");
            }
        }

        /// <summary>Merges the live list with the saved history and saves it again. Returns live giveaways plus the ones that
        /// ended in the last 30 days (EndedAt set): those that left the feed, and live ones whose end date has passed.</summary>
        public static List<Giveaway> WithHistory(List<Giveaway> live, DateTime now)
        {
            var old = LoadHistory();
            var liveIds = new HashSet<int>(live.Select(g => g.Id));
            var result = new List<Giveaway>();
            foreach (var g in live)
            {
                if (g.Ends.HasValue && g.Ends.Value < now)
                {
                    var prev = old.FirstOrDefault(o => o.Id == g.Id);
                    g.EndedAt = prev != null && prev.EndedAt.HasValue ? prev.EndedAt : g.Ends;
                }
                result.Add(g);
            }
            foreach (var o in old)
            {
                if (liveIds.Contains(o.Id)) continue;
                if (!o.EndedAt.HasValue) o.EndedAt = o.Ends.HasValue && o.Ends.Value < now ? o.Ends.Value : now;
                if ((now - o.EndedAt.Value).TotalDays <= KeepDays) result.Add(o);
            }
            SaveHistory(result.OrderByDescending(g => g.EndedAt ?? DateTime.MaxValue).Take(MaxHistory).ToList());
            return result;
        }

        static List<Giveaway> LoadHistory()
        {
            var list = new List<Giveaway>();
            try
            {
                if (!File.Exists(HistoryPath)) return list;
                var arr = Json.Parse(File.ReadAllText(HistoryPath, Encoding.UTF8)) as ArrayList;
                if (arr == null) return list;
                foreach (var o in arr)
                {
                    var d = o as IDictionary<string, object>; if (d == null) continue;
                    var g = new Giveaway
                    {
                        Title = S(d, "title"), Worth = S(d, "worth"), Type = S(d, "type"), Platforms = S(d, "platforms"),
                        Description = S(d, "description"), Instructions = S(d, "instructions"),
                        ThumbUrl = SafeUrl(S(d, "thumb")), OpenUrl = SafeUrl(S(d, "open")), PageUrl = SafeUrl(S(d, "page")),
                        Ends = Date(S(d, "ends")), EndedAt = Date(S(d, "endedAt")),
                    };
                    g.Published = Date(S(d, "published")) ?? DateTime.MinValue;
                    int n; if (!int.TryParse(S(d, "id"), out n) || g.Title.Length == 0) continue;
                    g.Id = n; list.Add(g);
                }
            }
            catch (Exception) { }   // a damaged history just starts again
            return list;
        }

        static void SaveHistory(List<Giveaway> list)
        {
            try
            {
                var rows = list.Select(g => new Dictionary<string, object> {
                    { "id", g.Id }, { "title", g.Title }, { "worth", g.Worth }, { "type", g.Type }, { "platforms", g.Platforms },
                    { "description", g.Description }, { "instructions", g.Instructions }, { "thumb", g.ThumbUrl }, { "open", g.OpenUrl }, { "page", g.PageUrl },
                    { "ends", Fmt(g.Ends) }, { "published", Fmt(g.Published) }, { "endedAt", Fmt(g.EndedAt) } }).ToArray();
                var path = HistoryPath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }.Serialize(rows), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
            }
            catch (Exception) { }
        }

        static string Fmt(DateTime? d) { return d.HasValue && d.Value != DateTime.MinValue ? d.Value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : ""; }

        static string S(IDictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture).Trim() : ""; }

        static DateTime? Date(string s)
        {
            DateTime d;
            return DateTime.TryParseExact(s, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null;
        }
    }
}
