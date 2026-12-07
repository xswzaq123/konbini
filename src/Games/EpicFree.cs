using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Konbini.Conversion;

namespace Konbini.Games
{
    /// <summary>Upcoming free games from Epic's own free-games feed (the one behind store.epicgames.com/free-games).
    /// GamerPower only lists live giveaways; Epic announces next week's games ahead. Same rules as GamerPower: only on the
    /// user's click, HTTPS from fixed hosts, size-capped; covers from Epic's image CDN; links open on the Epic store.</summary>
    public static class EpicFree
    {
        public const string FeedHost = "store-site-backend-static-ipv4.ak.epicgames.com";
        public const string FeedUrl = "https://store-site-backend-static-ipv4.ak.epicgames.com/freeGamesPromotions?locale=en-US&country=US&allowCountries=US";
        public const string ImageHost = "cdn1.epicgames.com";
        public const string StoreHost = "store.epicgames.com";
        const int MaxFeed = 4 * 1024 * 1024;

        /// <summary>Test switch: feed JSON to use instead of downloading.</summary>
        public static string FeedOverride;

        /// <summary>Games that will be free (100% off) but haven't started yet. Empty if Epic can't be reached: upcoming
        /// games are extra, so a failure here never hides the GamerPower list.</summary>
        public static List<Giveaway> FetchUpcoming(DateTime nowUtc)
        {
            try
            {
                string json = FeedOverride ?? Encoding.UTF8.GetString(GamerPower.Get(FeedUrl, MaxFeed));
                return Parse(json, nowUtc);
            }
            catch (Exception) { return new List<Giveaway>(); }
        }

        public static List<Giveaway> Parse(string json, DateTime nowUtc)
        {
            var list = new List<Giveaway>();
            var root = Json.Parse(json) as IDictionary<string, object>;
            var elements = Dig(root, "data", "Catalog", "searchStore", "elements") as ArrayList;
            if (elements == null) return list;
            foreach (var o in elements)
            {
                var e = o as IDictionary<string, object>; if (e == null) continue;
                var promos = Dig(e, "promotions") as IDictionary<string, object>;
                if (promos == null) continue;
                foreach (var offer in Offers(promos, "upcomingPromotionalOffers"))
                {
                    if (Num(Dig(offer, "discountSetting", "discountPercentage")) != 0) continue;   // 0 = the price becomes 0
                    var start = Utc(Dig(offer, "startDate") as string); var end = Utc(Dig(offer, "endDate") as string);
                    if (!start.HasValue || start.Value <= nowUtc) continue;
                    string title = Convert.ToString(Dig(e, "title")) ?? "";
                    if (title.Length == 0) continue;
                    string slug = PageSlug(e);
                    var g = new Giveaway
                    {
                        Title = title, Type = "Game", Platforms = "PC, Epic Games Store",
                        Worth = Convert.ToString(Dig(e, "price", "totalPrice", "fmtPrice", "originalPrice"), CultureInfo.InvariantCulture) ?? "",
                        Description = Convert.ToString(Dig(e, "description")) ?? "",
                        Instructions = "Free on the Epic Games Store from " + start.Value.ToLocalTime().ToString("dddd d MMMM, HH:mm") + ". Come back then to claim it.",
                        ThumbUrl = GamerPower.SafeUrlOn(Image(e), ImageHost),
                        OpenUrl = GamerPower.SafeUrlOn("https://store.epicgames.com/en-US/" + (slug.Length > 0 ? "p/" + slug : "free-games"), StoreHost),
                        StartsAt = start.Value.ToLocalTime(), Ends = end.HasValue ? end.Value.ToLocalTime() : (DateTime?)null,
                        Published = DateTime.MinValue,
                    };
                    if (g.Worth == "0" || g.Worth == "$0.00") g.Worth = "";
                    g.Id = -Math.Abs((title + start.Value.Ticks).GetHashCode() | 1);   // negative: never collides with GamerPower ids
                    list.Add(g);
                }
            }
            return list;
        }

        static IEnumerable<IDictionary<string, object>> Offers(IDictionary<string, object> promos, string key)
        {
            var groups = Dig(promos, key) as ArrayList;
            if (groups == null) yield break;
            foreach (var gr in groups)
            {
                var offers = Dig(gr, "promotionalOffers") as ArrayList;
                if (offers == null) continue;
                foreach (var of in offers) { var d = of as IDictionary<string, object>; if (d != null) yield return d; }
            }
        }

        /// <summary>The store page slug: from catalogNs.mappings, else offerMappings, else productSlug.</summary>
        static string PageSlug(IDictionary<string, object> e)
        {
            foreach (var key in new[] { "catalogNs.mappings", "offerMappings" })
            {
                object node = key.Contains('.') ? Dig(e, "catalogNs", "mappings") : Dig(e, key);
                var arr = node as ArrayList;
                if (arr == null) continue;
                foreach (var m in arr) { var s = Convert.ToString(Dig(m, "pageSlug")); if (Ok(s)) return s; }
            }
            var p = Convert.ToString(Dig(e, "productSlug"));
            if (Ok(p)) { int slash = p.IndexOf('/'); return slash > 0 ? p.Substring(0, slash) : p; }
            return "";
        }

        // slugs go into a URL path: letters, digits and dashes only
        static bool Ok(string s) { return !string.IsNullOrEmpty(s) && s != "[]" && s.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '/'); }

        static string Image(IDictionary<string, object> e)
        {
            var imgs = Dig(e, "keyImages") as ArrayList;
            if (imgs == null) return "";
            foreach (var want in new[] { "OfferImageWide", "DieselStoreFrontWide", "Thumbnail", "VaultClosed" })
                foreach (var i in imgs)
                    if (Convert.ToString(Dig(i, "type")) == want) return Convert.ToString(Dig(i, "url")) ?? "";
            return "";
        }

        static object Dig(object o, params string[] path)
        {
            foreach (var k in path)
            {
                var d = o as IDictionary<string, object>;
                if (d == null || !d.TryGetValue(k, out o)) return null;
            }
            return o;
        }

        static double Num(object o) { double d; return o != null && double.TryParse(Convert.ToString(o, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : -1; }

        static DateTime? Utc(string s)
        {
            DateTime d;
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d) ? d : (DateTime?)null;
        }
    }
}
