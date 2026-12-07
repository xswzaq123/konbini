using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Konbini.Colours
{
    /// <summary>Colour conversions, text formats and WCAG contrast.</summary>
    public static class ColourUtil
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }

        /// <summary>Reads "#3b82f6", "3B82F6", "#38f", "rgb(59, 130, 246)", "59,130,246" or "hsl(217, 91%, 60%)". Null if it isn't a colour.</summary>
        public static Color? Parse(string text)
        {
            string t = (text ?? "").Trim();
            var m = Regex.Match(t, @"^#?([0-9a-fA-F]{6}|[0-9a-fA-F]{3})$");
            if (m.Success)
            {
                string h = m.Groups[1].Value;
                if (h.Length == 3) h = new string(new[] { h[0], h[0], h[1], h[1], h[2], h[2] });
                int v = int.Parse(h, NumberStyles.HexNumber, Inv);
                return Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
            }
            m = Regex.Match(t, @"^(?:rgba?\s*\()?\s*(\d{1,3})\s*[, ]\s*(\d{1,3})\s*[, ]\s*(\d{1,3})\s*(?:[,/]\s*[\d.]+%?\s*)?\)?$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                int r = int.Parse(m.Groups[1].Value, Inv), g = int.Parse(m.Groups[2].Value, Inv), b = int.Parse(m.Groups[3].Value, Inv);
                if (r > 255 || g > 255 || b > 255) return null;
                return Color.FromArgb(r, g, b);
            }
            m = Regex.Match(t, @"^hsla?\s*\(\s*([\d.]+)(?:deg)?\s*[, ]\s*([\d.]+)%\s*[, ]\s*([\d.]+)%\s*(?:[,/]\s*[\d.]+%?\s*)?\)$", RegexOptions.IgnoreCase);
            if (m.Success)
            {
                double h = double.Parse(m.Groups[1].Value, Inv), s = double.Parse(m.Groups[2].Value, Inv), l = double.Parse(m.Groups[3].Value, Inv);
                if (s > 100 || l > 100) return null;
                return FromHsl(h, s / 100, l / 100);
            }
            return null;
        }

        public static void ToHsl(Color c, out double h, out double s, out double l)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            l = (max + min) / 2;
            if (d < 1e-9) { h = 0; s = 0; return; }
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            if (max == r) h = (g - b) / d + (g < b ? 6 : 0);
            else if (max == g) h = (b - r) / d + 2;
            else h = (r - g) / d + 4;
            h *= 60;
        }

        public static Color FromHsl(double h, double s, double l)
        {
            h = ((h % 360) + 360) % 360; s = Clamp01(s); l = Clamp01(l);
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = l - c / 2;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; } else if (h < 120) { r = x; g = c; b = 0; } else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; } else if (h < 300) { r = x; g = 0; b = c; } else { r = c; g = 0; b = x; }
            return Color.FromArgb(B(r + m), B(g + m), B(b + m));
        }

        public static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double sl, l; ToHsl(c, out h, out sl, out l);
            double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
            v = max; s = max < 1e-9 ? 0 : (max - min) / max;
        }

        static int B(double v) { return Math.Max(0, Math.Min(255, (int)Math.Round(v * 255))); }
        static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }

        /// <summary>The colour in each format the page offers, in order: name and text.</summary>
        public static List<KeyValuePair<string, string>> Formats(Color c)
        {
            double h, s, l, hv, sv, v; ToHsl(c, out h, out s, out l); ToHsv(c, out hv, out sv, out v);
            double k = 1 - Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
            Func<double, double> ck = x => k >= 1 ? 0 : (1 - x / 255.0 - k) / (1 - k);
            Func<double, string> p = x => Math.Round(x * 100).ToString(Inv);
            return new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("HEX", Hex(c)),
                new KeyValuePair<string, string>("RGB", "rgb(" + c.R + ", " + c.G + ", " + c.B + ")"),
                new KeyValuePair<string, string>("HSL", "hsl(" + Math.Round(h).ToString(Inv) + ", " + p(s) + "%, " + p(l) + "%)"),
                new KeyValuePair<string, string>("HSV", "hsv(" + Math.Round(hv).ToString(Inv) + ", " + p(sv) + "%, " + p(v) + "%)"),
                new KeyValuePair<string, string>("CMYK", "cmyk(" + p(ck(c.R)) + "%, " + p(ck(c.G)) + "%, " + p(ck(c.B)) + "%, " + p(k) + "%)"),
                new KeyValuePair<string, string>("Windows", c.R + ", " + c.G + ", " + c.B),
            };
        }

        /// <summary>WCAG relative luminance, 0–1.</summary>
        public static double Luminance(Color c)
        {
            Func<int, double> lin = v => { double x = v / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); };
            return 0.2126 * lin(c.R) + 0.7152 * lin(c.G) + 0.0722 * lin(c.B);
        }

        /// <summary>WCAG contrast ratio, 1–21.</summary>
        public static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>"AAA", "AA", "AA large" or "Fail" for body text at this contrast.</summary>
        public static string Grade(double ratio) { return ratio >= 7 ? "AAA" : ratio >= 4.5 ? "AA" : ratio >= 3 ? "AA large" : "Fail"; }

        /// <summary>Black or white, whichever reads better on this colour.</summary>
        public static Color TextOn(Color c) { return Contrast(c, Color.Black) >= Contrast(c, Color.White) ? Color.Black : Color.White; }
    }

    public class Palette
    {
        public string Name, Note;
        public List<Color> Colours = new List<Color>();
        public string[] Labels; // optional, one per colour (e.g. "50"…"900", "Background")
    }

    /// <summary>Palettes built from one colour by colour-wheel rules, plus random ideas and the main colours of an image.</summary>
    public static class Palettes
    {
        public static List<Palette> From(Color c)
        {
            double h, s, l; ColourUtil.ToHsl(c, out h, out s, out l);
            var list = new List<Palette>();
            Func<string, string, double[], Palette> wheel = (name, note, offsets) =>
            {
                var p = new Palette { Name = name, Note = note };
                foreach (var o in offsets) p.Colours.Add(o == 0 ? c : ColourUtil.FromHsl(h + o, s, l));
                return p;
            };
            list.Add(wheel("Complementary", "The opposite hue: the strongest contrast, good for one accent.", new double[] { 0, 180 }));
            list.Add(wheel("Analogous", "Neighbouring hues: calm and harmonious.", new double[] { -60, -30, 0, 30, 60 }));
            list.Add(wheel("Triadic", "Three hues evenly spaced: lively but balanced.", new double[] { 0, 120, 240 }));
            list.Add(wheel("Split complementary", "Your colour and the two beside its opposite: contrast that's easier to balance.", new double[] { 0, 150, 210 }));
            list.Add(wheel("Square", "Four hues evenly spaced: rich, best with one colour leading.", new double[] { 0, 90, 180, 270 }));

            var mono = new Palette { Name = "Monochrome", Note = "One hue, lighter and darker." };
            foreach (var dl in new[] { -0.3, -0.15, 0, 0.15, 0.3 }) mono.Colours.Add(dl == 0 ? c : ColourUtil.FromHsl(h, s, Clamp(l + dl, 0.04, 0.97)));
            list.Add(mono);
            list.Add(Shades(c));
            list.Add(UiTheme(c, false));
            list.Add(UiTheme(c, true));
            return list;
        }

        /// <summary>A 50–900 scale for design systems; your colour takes the step closest to its lightness.</summary>
        public static Palette Shades(Color c)
        {
            double h, s, l; ColourUtil.ToHsl(c, out h, out s, out l);
            var steps = new[] { "50", "100", "200", "300", "400", "500", "600", "700", "800", "900" };
            var ls = new[] { 0.97, 0.93, 0.86, 0.76, 0.65, 0.55, 0.46, 0.37, 0.28, 0.19 };
            var p = new Palette { Name = "Shades 50–900", Note = "A tint-to-shade scale, like design systems use. Yours is the closest step.", Labels = steps };
            int nearest = 0;
            for (int i = 1; i < ls.Length; i++) if (Math.Abs(ls[i] - l) < Math.Abs(ls[nearest] - l)) nearest = i;
            for (int i = 0; i < ls.Length; i++)
            {
                // Very light and very dark steps look better slightly less saturated.
                double ss = s * (ls[i] > 0.9 ? 0.85 : ls[i] < 0.25 ? 0.8 : 1);
                p.Colours.Add(i == nearest ? c : ColourUtil.FromHsl(h, ss, ls[i]));
            }
            return p;
        }

        /// <summary>An app or website theme with this colour as the accent.</summary>
        public static Palette UiTheme(Color accent, bool dark)
        {
            double h, s, l; ColourUtil.ToHsl(accent, out h, out s, out l);
            double ns = Math.Min(s, 0.12); // neutrals carry a hint of the accent's hue
            var p = new Palette { Name = dark ? "UI theme, dark" : "UI theme, light", Note = "Background, surface, border, muted text, text and your accent" + (dark ? " on dark." : ".") };
            p.Labels = new[] { "Background", "Surface", "Border", "Muted", "Text", "Accent" };
            if (dark) p.Colours.AddRange(new[] { ColourUtil.FromHsl(h, ns, 0.07), ColourUtil.FromHsl(h, ns, 0.12), ColourUtil.FromHsl(h, ns, 0.22), ColourUtil.FromHsl(h, ns, 0.62), ColourUtil.FromHsl(h, ns * 0.5, 0.93) });
            else p.Colours.AddRange(new[] { ColourUtil.FromHsl(h, ns, 0.98), Color.White, ColourUtil.FromHsl(h, ns, 0.88), ColourUtil.FromHsl(h, ns, 0.45), ColourUtil.FromHsl(h, ns, 0.12) });
            // The accent must stand out from the background: nudge its lightness until it reaches 3:1.
            Color a = accent; double al = l;
            for (int i = 0; i < 20 && ColourUtil.Contrast(a, p.Colours[0]) < 3; i++) { al += dark ? 0.03 : -0.03; a = ColourUtil.FromHsl(h, s, Clamp(al, 0.05, 0.95)); }
            p.Colours.Add(a);
            return p;
        }

        /// <summary>Random palettes around the colour: different rules, saturations and lightness each time.</summary>
        public static List<Palette> Ideas(Color c, int seed, int count)
        {
            var rnd = new Random(seed);
            double h, s, l; ColourUtil.ToHsl(c, out h, out s, out l);
            var names = new[] { "Soft pastel", "Bold pop", "Earthy", "Moody dark", "Fresh", "Retro", "Neon night", "Muted pro" };
            var list = new List<Palette>();
            var order = Enumerable.Range(0, names.Length).OrderBy(x => rnd.Next()).Take(count).ToList();
            foreach (int kind in order)
            {
                var p = new Palette { Name = names[kind], Note = "An idea around your colour. Shuffle for others." };
                var hues = new List<double> { h };
                int n = 5; double spread = 20 + rnd.NextDouble() * 140;
                for (int i = 1; i < n; i++) hues.Add(h + (rnd.Next(2) == 0 ? -1 : 1) * spread * (0.4 + rnd.NextDouble() * 0.8) * i / 2);
                for (int i = 0; i < n; i++)
                {
                    double ss, ll;
                    switch (kind)
                    {
                        case 0: ss = 0.45 + rnd.NextDouble() * 0.3; ll = 0.78 + rnd.NextDouble() * 0.12; break;
                        case 1: ss = 0.8 + rnd.NextDouble() * 0.2; ll = 0.45 + rnd.NextDouble() * 0.15; break;
                        case 2: ss = 0.25 + rnd.NextDouble() * 0.25; ll = 0.3 + rnd.NextDouble() * 0.35; hues[i] = 20 + (hues[i] - h) * 0.3 + rnd.NextDouble() * 30; break;
                        case 3: ss = 0.3 + rnd.NextDouble() * 0.4; ll = 0.12 + rnd.NextDouble() * 0.25; break;
                        case 4: ss = 0.55 + rnd.NextDouble() * 0.3; ll = 0.55 + rnd.NextDouble() * 0.25; break;
                        case 5: ss = 0.45 + rnd.NextDouble() * 0.25; ll = 0.45 + rnd.NextDouble() * 0.25; break;
                        case 6: ss = 0.95; ll = i == 0 ? 0.08 : 0.5 + rnd.NextDouble() * 0.1; break;
                        default: ss = 0.08 + rnd.NextDouble() * 0.2; ll = 0.25 + rnd.NextDouble() * 0.55; break;
                    }
                    p.Colours.Add(i == 0 && kind != 2 && kind != 6 ? c : ColourUtil.FromHsl(hues[i], ss, ll));
                }
                // Light to dark reads best.
                p.Colours = p.Colours.OrderByDescending(x => ColourUtil.Luminance(x)).ToList();
                list.Add(p);
            }
            return list;
        }

        /// <summary>The main colours of a picture, most common first (k-means on a small copy).</summary>
        public static unsafe Palette FromImage(Bitmap img, int count)
        {
            int w = Math.Max(1, Math.Min(96, img.Width)), hgt = Math.Max(1, img.Height * w / Math.Max(1, img.Width));
            var px = new List<double[]>();
            using (var small = new Bitmap(w, hgt, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.Bilinear; g.DrawImage(img, 0, 0, w, hgt); }
                var bd = small.LockBits(new Rectangle(0, 0, w, hgt), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < hgt; y++)
                    {
                        byte* row = (byte*)bd.Scan0 + y * bd.Stride;
                        for (int x = 0; x < w; x++)
                            if (row[x * 4 + 3] > 128) px.Add(new double[] { row[x * 4 + 2], row[x * 4 + 1], row[x * 4] });
                    }
                }
                finally { small.UnlockBits(bd); }
            }
            var p = new Palette { Name = "From the image", Note = "The picture's main colours, most common first." };
            if (px.Count == 0) return p;
            // k-means++ start, deterministic.
            var rnd = new Random(1);
            var cent = new List<double[]> { px[rnd.Next(px.Count)] };
            int k = Math.Min(count + 2, px.Count);
            while (cent.Count < k)
            {
                var d = px.Select(q => cent.Min(cc => Dist(q, cc))).ToArray();
                double total = d.Sum(), pick = rnd.NextDouble() * total;
                if (total <= 0) break;
                int idx = 0; for (double acc = 0; idx < d.Length; idx++) { acc += d[idx]; if (acc >= pick) break; }
                cent.Add(px[Math.Min(idx, px.Count - 1)]);
            }
            var label = new int[px.Count];
            for (int it = 0; it < 12; it++)
            {
                for (int i = 0; i < px.Count; i++) { int best = 0; for (int j = 1; j < cent.Count; j++) if (Dist(px[i], cent[j]) < Dist(px[i], cent[best])) best = j; label[i] = best; }
                for (int j = 0; j < cent.Count; j++)
                {
                    double r = 0, g = 0, b = 0; int n = 0;
                    for (int i = 0; i < px.Count; i++) if (label[i] == j) { r += px[i][0]; g += px[i][1]; b += px[i][2]; n++; }
                    if (n > 0) cent[j] = new[] { r / n, g / n, b / n };
                }
            }
            var sizes = new int[cent.Count]; foreach (var lb in label) sizes[lb]++;
            foreach (int j in Enumerable.Range(0, cent.Count).Where(j => sizes[j] > 0).OrderByDescending(j => sizes[j]))
            {
                var col = Color.FromArgb((int)Math.Round(cent[j][0]), (int)Math.Round(cent[j][1]), (int)Math.Round(cent[j][2]));
                // Skip near-duplicates so the palette shows distinct colours.
                if (p.Colours.Any(e => Dist(new double[] { e.R, e.G, e.B }, cent[j]) < 24 * 24)) continue;
                p.Colours.Add(col);
                if (p.Colours.Count == count) break;
            }
            return p;
        }

        static double Dist(double[] a, double[] b) { double r = a[0] - b[0], g = a[1] - b[1], bl = a[2] - b[2]; return r * r + g * g + bl * bl; }
        static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }

        /// <summary>Text for the clipboard: 0 hex list, 1 CSS custom properties, 2 JSON array.</summary>
        public static string Export(Palette p, int format)
        {
            var hex = p.Colours.Select(ColourUtil.Hex).ToList();
            string slug = Regex.Replace(p.Name.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
            switch (format)
            {
                case 1:
                    return ":root {\r\n" + string.Join("\r\n", hex.Select((x, i) => "  --" + slug + "-" + (p.Labels != null ? Regex.Replace(p.Labels[i].ToLowerInvariant(), @"[^a-z0-9]+", "-") : (i + 1).ToString(CultureInfo.InvariantCulture)) + ": " + x + ";").ToArray()) + "\r\n}";
                case 2:
                    return "[" + string.Join(", ", hex.Select(x => "\"" + x + "\"").ToArray()) + "]";
                default:
                    return string.Join(" ", hex.ToArray());
            }
        }
    }
}
