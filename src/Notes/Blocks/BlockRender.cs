using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Konbini.Notes
{
    /// <summary>Context a block type needs to build its picture. Colours that follow the note (the accent) come from here.</summary>
    public class RCtx
    {
        public Color Accent = Color.FromArgb(37, 99, 235);
    }

    /// <summary>One node of a block's picture. Block types build a tree of these; the same tree is turned into inline-styled
    /// HTML (<see cref="BlockHtml"/>) and painted natively (<see cref="BlockPaint"/>), so the editor and the export match.
    /// Sizes are CSS pixels. Colours may be translucent, so the picture works on any page colour; a null text colour inherits.</summary>
    public class RNode
    {
        public string K = "box";                  // box, text, img, rule, bar
        public List<RNode> Kids = new List<RNode>();

        // box
        public Color Bg = Color.Transparent, Bg2 = Color.Transparent;   // Bg2 set = gradient (diagonal)
        public Color Border = Color.Transparent; public int BorderW; public string Sides = "ltrb";
        public Color Bar = Color.Transparent; public int BarW;          // accent bar on the left edge
        public int Radius, PadX, PadY, Gap;
        public int Cols, MinColW;                 // grid: up to Cols columns, never narrower than MinColW (fewer columns when narrow)
        public bool Flow, Fit;                    // Flow: children side by side, wrapping. Fit: only as wide as its content
        public string Self = "left";              // where a Fit box or an image sits in its parent: left, center, right
        public string Justify = "left";           // Flow: left, center, right, between
        public string Href;

        // text
        public string Text = "";
        public float Size = 1f, Fade = 1f;
        public bool Bold, Italic, Symbol, Mono;
        public Color? Fg;
        public string Align = "left";

        // img, bar, rule
        public string Src, Alt;
        public int WidthPct = 100;
        public float Pct;
        public Color Fill = Color.Transparent;
        public string Style = "line";

        // layout result (relative to the parent's top-left corner)
        public Rectangle R;
        public List<string> Lines;

        public RNode Add(params RNode[] k) { Kids.AddRange(k); return this; }
        public bool HasSide(char c) { return Sides.IndexOf(c) >= 0; }
    }

    /// <summary>Colour helpers shared by the block types.</summary>
    public static class Pal
    {
        public static readonly string[] Swatches = { "#2563eb", "#16a34a", "#d97706", "#dc2626", "#7c3aed", "#db2777", "#0d9488", "#475569", "#111827" };

        static readonly Regex HexRx = new Regex("^#[0-9a-fA-F]{6}$");
        public static bool IsHex(string s) { return s != null && HexRx.IsMatch(s); }
        public static Color Parse(string s, Color def)
        {
            if (!IsHex(s)) return def;
            return Color.FromArgb(Convert.ToInt32(s.Substring(1, 2), 16), Convert.ToInt32(s.Substring(3, 2), 16), Convert.ToInt32(s.Substring(5, 2), 16));
        }
        public static string Hex(Color c) { return "#" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2"); }
        public static Color A(Color c, int alpha) { return Color.FromArgb(alpha, c.R, c.G, c.B); }
        public static Color Neutral(int alpha) { return Color.FromArgb(alpha, 128, 128, 128); }
        public static Color Contrast(Color bg) { return (bg.R * 299 + bg.G * 587 + bg.B * 114) / 1000 > 150 ? Color.FromArgb(17, 24, 39) : Color.White; }
        public static Color Darken(Color c, float t) { return Color.FromArgb(c.A, (int)(c.R * (1 - t)), (int)(c.G * (1 - t)), (int)(c.B * (1 - t))); }
        public static Color Mix(Color a, Color b, float t) { return Color.FromArgb((int)(a.R * (1 - t) + b.R * t), (int)(a.G * (1 - t) + b.G * t), (int)(a.B * (1 - t) + b.B * t)); }
        /// <summary>A colour laid over an opaque one.</summary>
        public static Color Over(Color under, Color top)
        {
            float a = top.A / 255f;
            return Color.FromArgb((int)(under.R * (1 - a) + top.R * a), (int)(under.G * (1 - a) + top.G * a), (int)(under.B * (1 - a) + top.B * a));
        }
    }

    /// <summary>Turns a block's picture into HTML with inline styles (so it shows in Obsidian and in the export). Every user string is escaped;
    /// only http, https and mailto links and vault-relative images get through.</summary>
    public static class BlockHtml
    {
        public static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '&': sb.Append("&amp;"); break;
                    case '<': sb.Append("&lt;"); break;
                    case '>': sb.Append("&gt;"); break;
                    case '"': sb.Append("&quot;"); break;
                    case '\'': sb.Append("&#39;"); break;
                    default: if (c >= ' ' || c == '\n' || c == '\t') sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>The link if it is http, https or mailto (a bare "example.com" becomes https), else null.</summary>
        public static string SafeHref(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            foreach (char c in s) if (c < ' ' || c == ' ' || c == '"' || c == '<' || c == '>' || c == '\\' || c == '`') return null;
            if (s.IndexOf(':') < 0 && s.IndexOf('.') > 0 && !s.StartsWith("/") && !s.StartsWith(".")) s = "https://" + s;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u)) return null;
            if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeMailto) return null;
            return u.Scheme == Uri.UriSchemeMailto ? "mailto:" + u.UserInfo + (u.UserInfo.Length > 0 ? "@" : "") + u.Host : u.AbsoluteUri;
        }

        static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg" };

        /// <summary>A vault-relative image path with forward slashes ("assets/pic.png"), or null if it isn't one.</summary>
        public static string SafeImage(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim().Replace('\\', '/');
            if (s.IndexOf(':') >= 0 || s.StartsWith("/") || s.Length > 260) return null;
            foreach (char c in s) if (c < ' ' || c == '"' || c == '<' || c == '>' || c == '|' || c == '?' || c == '*') return null;
            foreach (var seg in s.Split('/')) if (seg == ".." || seg == "." || seg.Length == 0) return null;
            if (Array.IndexOf(ImageExt, System.IO.Path.GetExtension(s).ToLowerInvariant()) < 0) return null;
            return s;
        }

        public static string MimeOf(string path)
        {
            switch (System.IO.Path.GetExtension(path).ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".gif": return "image/gif";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                case ".svg": return "image/svg+xml";
                default: return "image/jpeg";
            }
        }

        /// <summary>For the note's own file: the image path as a relative URL (spaces and symbols escaped).</summary>
        public static string RelativeUrl(string rel)
        {
            var parts = rel.Split('/');
            for (int i = 0; i < parts.Length; i++) parts[i] = Uri.EscapeDataString(parts[i]);
            return string.Join("/", parts);
        }

        /// <summary>The block as HTML for the note file: images are written as relative URLs.</summary>
        public static string Generate(BlockData d, Color accent)
        {
            var t = d.T; if (t == null) return "";
            var root = t.Build(d, new RCtx { Accent = accent });
            var sb = new StringBuilder();
            E(sb, root, RelativeUrl, true);
            return sb.ToString().TrimEnd('\n');
        }

        /// <summary>The block as HTML with its images turned into whatever <paramref name="img"/> returns (null = missing).</summary>
        public static string Generate(BlockData d, Color accent, Func<string, string> img)
        {
            var t = d.T; if (t == null) return "";
            var sb = new StringBuilder();
            E(sb, t.Build(d, new RCtx { Accent = accent }), img, true);
            return sb.ToString().TrimEnd('\n');
        }

        static string F(float v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }

        public static string Css(Color c)
        {
            if (c.A >= 255) return Pal.Hex(c);
            return "rgba(" + c.R + "," + c.G + "," + c.B + "," + F(c.A / 255f) + ")";
        }

        static string SelfCss(string s) { return s == "center" ? "center" : s == "right" ? "flex-end" : "flex-start"; }

        static void E(StringBuilder sb, RNode n, Func<string, string> img, bool root)
        {
            switch (n.K)
            {
                case "text":
                    {
                        string href = n.Href != null ? SafeHref(n.Href) : null;
                        string tag = href != null ? "a" : "div";
                        var st = new StringBuilder("margin:0;font-size:" + F(n.Size) + "em;line-height:1.5;overflow-wrap:anywhere;");
                        if (n.Bold) st.Append("font-weight:700;");
                        if (n.Italic) st.Append("font-style:italic;");
                        if (n.Symbol) st.Append("font-family:'Segoe UI Symbol','Apple Symbols','Noto Sans Symbols',sans-serif;");
                        if (n.Mono) st.Append("font-family:Consolas,Menlo,monospace;");
                        if (n.Fg.HasValue) st.Append("color:" + Css(n.Fg.Value) + ";");
                        if (n.Fade < 1f) st.Append("opacity:" + F(n.Fade) + ";");
                        if (n.Align != "left") st.Append("text-align:" + n.Align + ";");
                        if (href != null) st.Append("text-decoration:underline;");
                        if (root) st.Append("margin:0.85em 0;");
                        sb.Append('<').Append(tag);
                        if (href != null) sb.Append(" href=\"").Append(Esc(href)).Append("\"");
                        sb.Append(" style=\"").Append(st).Append("\">").Append(Esc(n.Text).Replace("\n", "<br/>")).Append("</").Append(tag).Append(">\n");
                        break;
                    }
                case "img":
                    {
                        string safeSrc = n.Src == null ? null : SafeImage(n.Src), url = safeSrc != null ? img(safeSrc) : null;
                        string st = "display:block;width:" + n.WidthPct + "%;max-width:100%;height:auto;border-radius:" + n.Radius + "px;align-self:" + SelfCss(n.Self) + ";";
                        if (url == null)
                            sb.Append("<div style=\"box-sizing:border-box;padding:28px 12px;border:1px dashed rgba(128,128,128,0.55);border-radius:8px;text-align:center;opacity:0.6;font-size:0.9em\">Image: ").Append(Esc(safeSrc ?? "none chosen")).Append("</div>\n");
                        else
                            sb.Append("<img src=\"").Append(Esc(url)).Append("\" alt=\"").Append(Esc(n.Alt ?? "")).Append("\" style=\"").Append(st).Append("\"/>\n");
                        break;
                    }
                case "rule":
                    {
                        string col = Css(n.Border);
                        string st;
                        switch (n.Style)
                        {
                            case "dashed": st = "border-top:2px dashed " + col; break;
                            case "dotted": st = "border-top:3px dotted " + col; break;
                            case "thick": st = "height:4px;border-radius:2px;background:" + col; break;
                            case "gradient": st = "height:2px;background:linear-gradient(90deg,transparent," + col + ",transparent)"; break;
                            default: st = "border-top:1px solid " + col; break;
                        }
                        sb.Append("<div style=\"height:0;").Append(st).Append(";\"></div>\n");
                        break;
                    }
                case "bar":
                    sb.Append("<div style=\"height:10px;border-radius:5px;overflow:hidden;background:").Append(Css(n.Bg)).Append("\"><div style=\"width:").Append(F(n.Pct)).Append("%;height:100%;border-radius:5px;background:").Append(Css(n.Fill)).Append("\"></div></div>\n");
                    break;
                default: EBox(sb, n, img, root); break;
            }
        }

        static void EBox(StringBuilder sb, RNode n, Func<string, string> img, bool root)
        {
            string href = n.Href != null ? SafeHref(n.Href) : null;
            string tag = href != null ? "a" : "div";
            var st = new StringBuilder("box-sizing:border-box;");
            if (n.Bg2.A > 0) st.Append("background:linear-gradient(135deg," + Css(n.Bg) + "," + Css(n.Bg2) + ");");
            else if (n.Bg.A > 0) st.Append("background:" + Css(n.Bg) + ";");
            if (n.BorderW > 0)
            {
                if (n.Sides == "ltrb") st.Append("border:" + n.BorderW + "px solid " + Css(n.Border) + ";");
                else
                {
                    if (n.HasSide('l')) st.Append("border-left:" + n.BorderW + "px solid " + Css(n.Border) + ";");
                    if (n.HasSide('r')) st.Append("border-right:" + n.BorderW + "px solid " + Css(n.Border) + ";");
                    if (n.HasSide('t')) st.Append("border-top:" + n.BorderW + "px solid " + Css(n.Border) + ";");
                    if (n.HasSide('b')) st.Append("border-bottom:" + n.BorderW + "px solid " + Css(n.Border) + ";");
                }
            }
            if (n.BarW > 0) st.Append("border-left:" + n.BarW + "px solid " + Css(n.Bar) + ";");
            if (n.Radius > 0) st.Append("border-radius:" + n.Radius + "px;");
            if (n.PadX > 0 || n.PadY > 0) st.Append("padding:" + n.PadY + "px " + n.PadX + "px;");
            if (n.Cols > 0)
            {
                int d = (n.Cols - 1) * n.Gap;
                st.Append("display:grid;grid-template-columns:repeat(auto-fill,minmax(max(" + n.MinColW + "px,calc((100% - " + d + "px)/" + n.Cols + " - 0.5px)),1fr));");
                if (n.Gap > 0) st.Append("gap:" + n.Gap + "px;");
            }
            else if (n.Flow)
            {
                st.Append("display:flex;flex-wrap:wrap;align-items:center;gap:" + n.Gap + "px;justify-content:" + (n.Justify == "between" ? "space-between" : SelfCss(n.Justify)) + ";");
            }
            else
            {
                st.Append("display:flex;flex-direction:column;");
                if (n.Gap > 0) st.Append("gap:" + n.Gap + "px;");
            }
            if (n.Fit) st.Append("width:fit-content;max-width:100%;align-self:" + SelfCss(n.Self) + ";");
            if (href != null) st.Append("text-decoration:none;color:inherit;");
            if (root) st.Append("margin:0.85em 0;");
            sb.Append('<').Append(tag);
            if (href != null) sb.Append(" href=\"").Append(Esc(href)).Append("\"");
            sb.Append(" style=\"").Append(st).Append("\">\n");
            foreach (var k in n.Kids) E(sb, k, img, false);
            sb.Append("</").Append(tag).Append(">\n");
        }
    }
}
